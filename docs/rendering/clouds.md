# Clouds

Clouds and cloud shadows on the physical sky ([ADR 0297](../../memory/decisions/0297-clouds-and-cloud-shadows.md),
engine issue #257). One cloud layer, whose `Coverage` a game animates from fair weather (0) to overcast (1), drawn in
one of two tiers with the same settings:

- **Volumetric** (the default): a quarter-resolution ray march through the layer with temporal reprojection. It works
  from the ground, inside the layer and from above it.
- **Layer**: a 2D sheet drawn by the sky shader, the low-end fallback.

Both tiers read one cloud field, so they put the clouds in the same places, and the clouds' shadows on the ground are
the same in both. The shadows dim every directional light (the sun and the moon) on every lit surface, in the water and
in the volumetric fog. The sky's lighting capture draws the Layer tier, so ambient light and reflections follow the
clouds.

Clouds exist only on the physical sky (`Sky.Mode = Physical`): it is the sky with an atmosphere and the sun and moon
inputs that light them. On the other sky types the cloud settings are ignored.

## From a game

```csharp
var sky = new Sky
{
    Mode = SkyEnvironmentType.Physical,
    CloudsEnabled = true,
    CloudCoverage = 0.35f,      // 0 clear … 1 overcast
    CloudBaseHeight = 1500f,    // world Y of the layer's bottom (m)
    CloudThickness = 1500f,     // m
    CloudWindSpeed = 12f,       // m/s along WorldEnvironment.WindDirection (XZ)
};
scene.AddChild(new WorldEnvironment { Sky = sky, AmbientSource = AmbientSource.Sky });
scene.AddChild(new DayNightCycle { TimeOfDay = 16f, DayLengthSeconds = 24f * 60f });

// A storm rolls in.
sky.CloudCoverage = MathF.Min(1f, sky.CloudCoverage + delta * 0.1f);
```

Every setting is a flat export on `Sky`, in the "Clouds" group beside "Night":

| Property | Default | Effect |
|---|---|---|
| `CloudsEnabled` | false | Off by default. Ignored unless `Mode` is `Physical`. |
| `CloudCoverage` | 0.4 | How much of the sky the layer covers. 0 draws nothing (the clouds are inactive); 1 is a closed overcast. |
| `CloudDensity` | 0.02 | Extinction per metre at full local density. 1500 m at 0.02 is an optical depth of 30: thick clouds are opaque. |
| `CloudBaseHeight` | 1500 m | The world Y of the layer's bottom (the scene's Y, not `AltitudeMeters`). |
| `CloudThickness` | 1500 m | The layer's depth. The Layer tier draws a sheet at its middle. |
| `CloudScale` | 4000 m | The size of the field's features. The field repeats every 8 × `CloudScale` (32 km at the default). |
| `CloudWindSpeed` | 10 m/s | How fast the layer drifts along `WorldEnvironment.WindDirection`, projected onto XZ. |
| `CloudShadowStrength` | 1 | How much the clouds shadow directional lights (0: no shadows; the clouds still draw). |
| `CloudOffset` | runtime | The integrated drift (XZ, m). `WorldEnvironment.OnProcess` adds `direction × CloudWindSpeed × delta`, so it pauses with the tree, follows `TimeScale`, and a speed change never makes it jump. Tests and cutscenes set it. |
| `CloudMoonIlluminance` | 0 | The moon's illuminance on the clouds (linear RGB). A `DayNightCycle` sets it from its moon (`MoonColor`, linear, × the moon light's energy), so the clouds are lit by the cycle's stylized moon. |

`Sky.CloudsActive` is true when the clouds draw: enabled, physical, coverage and density above 0.

The tier is a project setting, like the volumetric fog's ([ADR 0276](../../memory/decisions/0276-volumetric-fog-quality-tier.md)):
`rendering.cloudQuality` in `project.mfproj` (`Volumetric` default, or `Layer`) → `RenderServer.CloudQuality`, set by
`GameHost` before the first frame. A game changes the tier, not its scenes.

The Demo's "Sky & Clouds" scene (`sky_clouds`) orbits a camera under the clouds with sliders for the hour, the coverage,
the wind and the shadow strength.

## The cloud field

`include/clouds.slang` defines the field once for every tier and every shadow; `CloudField` is its C# mirror (unit
tests, the CPU). They are kept in step: `CloudShadowTests.ShaderMatchesCloudField` compares the shadow the `clouds`
scene draws with `CloudField.Shadow` at the same points.

- **Noise.** `CloudField.Noise`: three octaves of tiling gradient (Perlin) noise with a quintic fade, weights ½, ¼, ⅛.
  The base octave's cells are 2 `CloudScale` units wide; the others run at about 2 × and 4 × its frequency on lattices
  rotated 26.6° and 14° (`q = ½ M p + shift`, `M` = [[2, 1], [−1, 2]] and [[4, 1], [−1, 4]]) and shifted, so no two
  octaves share a lattice line or vertex. Integer rotations keep the field tiling every 8 units: each octave's
  gradients are hashed (PCG) from the cell's place in one period (`adj(M) · cell mod 4 det M`). The sum is stretched by
  `smoothstep(−0.25, 0.25, n / 0.875)` to use the whole 0..1 range, so about `coverage` of the sky is covered.
- **The baked field.** The noise is baked once per process over one period into a 512² `R16_UNORM` texture
  (`CloudField.Texels`; one texel is `CloudScale / 64`, 62.5 m at the default) and bound at **set 0, binding 12**
  (`FrameContext.CloudFieldBinding`, `cloudFieldMap`) with a linear, repeating sampler, in every frame set and in the
  sky capture's sets. `cloudFieldAt` takes one hardware bilinear tap (between texel centres, wrapping);
  `CloudField.Sample` does the same on the CPU. One tap replaces the noise's twelve hashes in the sky, the shadows and
  the march. It costs one sampler of the fragment stage's 16 (12 in the mesh layout, 13 on terrain; [Rendering features
  → Binding budget](rendering-features.md#binding-budget)).
- **Coverage.** `saturate((n − (1.1 − 1.2 · coverage)) / 0.25)`: coverage 0 leaves nothing, 1 leaves almost every
  texel at full density, and the edge between cloud and clear sky spans a quarter of the noise's range.
- **Density** at a world XZ: the coverage of the field at `(xz − CloudOffset) / CloudScale`, from 0 to 1; times
  `CloudDensity`, it is extinction per metre.
- **Shadow** of a directional light L at a world point p (`cloudShadow`, `CloudField.Shadow`):
  1. Follow L from p to the middle of the layer: `xz = p.xz + L.xz × (mid − p.y) / max(L.y, 0.05)`.
  2. Take the density there.
  3. `T = exp(−density × CloudDensity × CloudThickness / max(L.y, 0.05))`.
  4. `shadow = lerp(1, T, CloudShadowStrength)`, faded to 1 from the layer's base to its top, so points above the
     layer are lit.

The drift offset is wrapped into one period of the field (`CloudField.WrapOffset`) before it is packed, so a long
session keeps float precision; the field is unchanged by the wrap.

### Frame data

`FrameData` (`include/frame.slang`, std140) carries six cloud rows after the terrain macro rows (720 → 816 bytes),
packed by `WorldEnvironment.CloudFrameData` and all zero without clouds (`cloudsActive()` is then false and every cloud
function returns before its tap):

| Row | Contents |
|---|---|
| `cloudLayer` | base height, thickness, coverage, density |
| `cloudField` | drift offset xy (wrapped, relative to the [render origin](render-origin.md)), 1 / scale, shadow strength |
| `cloudSun` | the sun's illuminance at the clouds (rgb: `SkyIlluminance` through the atmosphere to the layer's middle, `ResolvePhysicalSun`); w = 1 when the Volumetric tier draws the clouds |
| `cloudSunDirection` | xyz towards the sun |
| `cloudMoon` | `Sky.CloudMoonIlluminance` (rgb) |
| `cloudMoonDirection` | xyz towards the moon (`Sky.MoonDirection`) |

## Cloud shadows

`cloudShadow(worldPos, L)` is its own factor on every directional light, not part of the shadow map's term: it applies
with or without shadow maps (`RenderServer.ShadowsEnabled`, `ShadowOpacity`), to the moon as to the sun, after the
`ShadowOpacity` lerp. It is in every path that lights with a directional light:

- `include/lights.slang` (both directional loops), so surface shaders (ADR 0237) get it through `mainframe.spatial`;
- `include/foliage_lighting.slang`;
- `include/water.slang` (`waterLights`, `waterDiffuseLight`), `Water/WaterScene` and `Water/Spray`;
- `Post/VolumetricFogMarch` (the sun's visibility), so the fog's shafts dim under a cloud.

The shadow follows the 2D field in both tiers: it matches the volume's coverage, not its 3D detail.

## The Layer tier

`Sky.Physical.vk.frag` (`layerClouds`) intersects the view ray with a sphere at the layer's middle, centred on the
planet, so the sheet curves down to the horizon instead of meeting it at infinity. At the hit:

- **Opacity:** `1 − exp(−optical depth)` along the view ray through the sheet's thickness.
- **Light:** the sun (`cloudSun`) and the moon (`cloudMoon`) through `cloudLightFrom`: a two-lobe Henyey–Greenstein phase
  × the transmittance of a light path through the layer towards the light (its elevation clamped to 0.25), plus a
  multiple-scattering term (`0.35 · exp(−0.05 τ)`) that keeps thick clouds light grey instead of black; and the sky's
  ambient (the sky-view LUT's zenith radiance × the sky scale, plus the night glow).
- **Distance:** the sheet fades into the sky behind it over 30 km (`exp(−d / 30 km)`), so far clouds take the horizon's
  colour.

The result is `sky × T + cloud`, drawn before the sun and moon discs and the stars, which the clouds then dim, and before
`applySkyFog`. With the camera above the layer's middle the Layer tier draws no clouds (they would be under the ground's
geometry); the ground keeps its cloud shadows.

## The Volumetric tier

`VolumetricCloudsEffect` (`Rendering/Post/VolumetricClouds.cs`) is a `BeforeTonemap` post effect, order
`PostEffectOrder.VolumetricClouds` = 40, before the volumetric fog (50): the clouds are far, the fog near. It runs when
the view's world has active clouds and `RenderServer.CloudQuality` is `Volumetric` (`WorldEnvironment.VolumetricCloudSettings`),
in the main view and in sub-viewports with post processing. The sky shader then skips its layer (`cloudSun.w` = 1).
The capture keeps drawing the Layer tier: it is cheap, and the ambient light it gives is close enough.

| Pass | Target | What |
|---|---|---|
| March | `volumetric clouds march`, ¼ res, `RGBA16F` | `Post/VolumetricCloudsMarch.vk.frag`, below. rgb = in-scatter, a = transmittance. |
| Temporal | `volumetric clouds` history pair, ½ res | `Post/VolumetricCloudsTemporal.vk.frag`, a temporal reconstruction ([below](#temporal-reconstruction)): each history texel gathers the 2 × 2 march samples on its side of its home texel, weighted by the distance from each sample's point in its footprint to the texel's centre and by depth agreement; reprojects its centre ray (unjittered) at a fixed 4 km (the clouds' distance) through `prevViewProjection`, samples the history there, clips to the march neighbourhood's variance box (γ = 2) and blends 0.05 × the gather's weight (at most 1). Where none of the 3 × 3 march texels holds cloud it writes empty before any depth read. |
| Composite | the scene colour, full res, blended | `Post/VolumetricCloudsComposite.vk.frag`: a depth-aware 2 × upsample of the history (as the fog's composite), blended into the scene colour in a render pass that loads it (`BlendMode.PremultipliedKeepAlpha`: `rgb = in-scatter + scene · T`, the scene's alpha, TAA's reactive mask, kept), so no copy is read or written back. Where one bilinear tap shows the four texels empty it returns before the depth reads, and a sky pixel among sky texels takes that tap as it is. |

The march, per texel:

- **The ray.** The cloud shell lies between two spheres about the planet's centre (straight below the camera, radius
  `Sky` atmosphere's bottom radius) at the layer's base and top. The view ray's stretch inside it is found for a camera
  below, inside or above the shell, with the shells' roots written without cancellation (the planet's radius is 6360
  km), and ends at the scene's surface or 120 km. A camera below the layer whose ray meets the ground first draws
  nothing. The ray goes through a point of the texel's 4 × 4 footprint that moves every frame: an R2 sequence, shifted
  per texel by interleaved gradient noise, through the projection without TAA's jitter. The temporal pass averages the
  footprint, so a far texel, whose rays cross kilometres of field (one quarter-resolution row near the horizon spans
  about 4 km of the layer), shows the footprint's mean instead of one point that changes with every sub-pixel move.
- **Steps.** 32 steps over that stretch, offset by interleaved gradient noise that turns each frame (the temporal pass
  averages it); the march stops when the transmittance drops under 0.01. Up to 64 steps on long rays (a step capped at
  400 m) was measured and did not steady the horizon: the footprint, not the step, was the cause.
- **Density.** The baked field (one bilinear tap through a linear, repeating sampler) × a height profile eroded by the
  fog's 32³ detail noise (period 1.8 km, strength 0.35). The profile is a dome: a height signal runs from 0 where the
  noise crosses the coverage threshold to 1 at the field's peak (`(n − t) / (1 − t)`, at least the Layer tier's edge
  width), and the cloud stands where it exceeds h² (h the relative height), so tops are rounded at √signal and of every
  height, sides steep at the base: `saturate(10 h) · saturate(4 (signal − h²))`. The height is measured above the
  curved ground.
- **Light.** The sun and the moon through `cloudLightFrom` (as the Layer tier), with the optical depth towards each
  from 4 taps of the profile along the light (at 6, 18, 40 and 75 % of the thickness); the sky's ambient from the
  irradiance cube's zenith (`iblDiffuse(up)`), brighter towards the top. Integrated with albedo 1 as Hillaire (2015)
  does.
- **Distance.** The in-scatter and opacity fade over 30 km of the clouds' transmittance-weighted mean depth (as the
  sheet does), then take the analytic fog's aerial perspective at that depth (`applyFog`), so distant clouds fade like
  the hills.

The march reads the field through the frame set (binding 12); its set 1 holds the scene depth and the detail volume. `RenderServer.VolumetricCloudsGpuMilliseconds` reads its GPU zone, "volumetric clouds".

### Temporal reconstruction

Issue #297: the clouds' edges were stepped blocks that did not settle. Two causes, both fixed:

- **The upsample.** The temporal pass used to average each quarter-resolution texel's whole footprint (the right answer
  for far clouds, whose rays cross kilometres of field) and the composite upsampled that 4 ×: a bilinear 4 × upsample of
  an edge between opaque cloud and sky shows the texel grid as soft blocks, at any window size (the blocks were 5.3
  pixels with TAAU at 0.75, and the same with the march at full resolution was clean). The march now writes where each
  sample was taken (`cloudSubTexel` in `include/cloud_samples.slang`, shared by both passes), and the history is at half
  resolution: each history texel weights the 2 × 2 march samples nearest it (the others are at least 3 pixels away,
  where the weight is at most 0.14) by a Gaussian (σ = 0.75 history texels) of the distance from their footprint points
  to its centre, skipping samples whose depth disagrees with its own (sky against a surface, surfaces more than 5 %
  apart). The blend weight is 0.05 × the gather's total weight (at most 1; about 0.85 on average), so a still view
  converges as before, to the clouds at half resolution instead of each footprint's mean. This is the reconstruction
  Unreal's volumetric render target does by default (trace at ¼, reconstruct at ½, upsample) and the idea of Horizon
  Zero Dawn's clouds (each frame updates a fraction of the pixels; the history holds the full resolution). The composite
  then upsamples 2 ×, with its depth weights as before.
- **The shape.** The old profile, `saturate(10 h) · saturate(4 (d − 0.9 h))` on the Layer tier's density `d`, used a
  density that saturates within a quarter of the noise's range: every cloud core became a column with a flat lid at
  the layer's top and near-vertical sides. The dome profile above rounds the tops, as Schneider's Nubis clouds round
  theirs by raising the coverage threshold with height.

The value noise the field used until issue #299 drew its contours along its lattice's axes, which showed as small
steps along the diagonal edges of gaps between clouds. A domain warp of the march's field lookup by the detail volume
(±⅛ of the scale) was tried and did not remove them; the gradient noise on rotated lattices ([The cloud
field](#the-cloud-field)) did.

## The lighting capture

`SkyRadiance` captures the sky with the clouds (Layer tier), so overcast darkens and greys the ambient light and
reflections show the clouds. Its six capture sets carry binding 12 and their `FrameData` cloud rows
(`SkyRadiance.CaptureClouds`: the frame's rows with `cloudSun.w` = 0 and the offset quantized to `CloudScale / 16`). The
capture's cloud rows join the bake key; the per-slot camera blocks are rewritten only when they change. So:

- a drifting layer re-bakes about every 250 m of drift (25 s at 10 m/s);
- an animated coverage re-bakes at most every `MinFramesBetweenBakes` (4) frames, as a moving sun does.

## Frame order

- The Layer tier adds no pass: the sheet is in the sky draw (step 6, `RenderMain`, first) and in the capture
  (`RenderOffscreen`); the shadow is in the lit shaders.
- The Volumetric tier adds three passes at the head of the `BeforeTonemap` stage (step 7), before the fog and TAA: the
  march at ¼ of the render resolution, the temporal reconstruction at ½, the composite at full. TAA then smooths the
  edges they upsample.

## Cost

Measured with the GPU profiler's zones on the reference machine (MacBook Pro M5, MoltenVK) at 3024 × 1898: the render
tests' `clouds` (Layer) and `clouds-volumetric` scenes, variant 0 (noon, coverage 0.5, about half the frame sky), 500
frames each (`--profile --size 3024x1898`), three runs. The GPU was shared with other sessions' render runs throughout,
which inflates every zone, so the table gives each zone's per-frame minimum and 10th percentile, and the tonemap pass
(one full-resolution pass with one tap) as a yardstick.

| What | Measured (min / p10) | Target |
|---|---|---|
| Scene pass, no clouds | 6.01–6.07 / 6.08–6.26 ms | |
| Layer tier: the scene pass's added cost (sky layer + cloud shadows) | +0.87 / +0.9 ms | |
| … of which the cloud shadows (the Volumetric tier's scene pass, whose sky skips the layer) | +0.36 / +0.4 ms | ≤ 0.1 ms |
| … of which the sky's layer | +0.5 ms | ≤ 0.1 ms |
| Volumetric tier: "volumetric clouds" (march, temporal, composite) | 2.1–2.4 / 2.5 ms (p50 2.6) | ≤ 1.5 ms |
| … the march (¼ res, 32 steps) | 0.44–0.7 / 0.9 ms | |
| … the temporal pass (¼ res) | 0.21 / 0.23 ms | |
| … the composite (full res, blended) | 1.2 / 1.3 ms | |
| Yardstick: the tonemap pass | 0.54–0.9 / 0.87–0.97 ms | |

The targets are missed. On this machine a full-resolution pass that does almost nothing costs about as much as the
targets allow several of, so the floor is per-pixel work at 5.7 Mpx: the cloud shadow is one bilinear tap per
directional light on every lit pixel, the layer one to three taps per sky pixel, and the Volumetric tier's composite one
full-resolution pass. What the measurements changed: the baked field (the procedural noise cost about 3 ms in the sky and
1.5 ms of shadow), a hardware tap instead of four loads (halved the Layer tier), the blended composite instead of a
composite and a copy (−0.5 ms), the composite's early-outs (−0.6 ms), 32 steps and 4 light taps instead of 48 and 6
(a smaller gain). A re-measure on a quiet machine is a human check; a `Medium` tier (⅛ resolution) and a half-resolution
composite are the next levers if Walkaway's budget needs them.

The half-resolution reconstruction (issue #297) costs about 0.1 ms: variants 0 and 20 of `clouds-volumetric` at
1920 × 1080 with TAA, 300 frames, two runs each on a shared GPU, gave "volumetric clouds" 0.68–0.80 ms before and
0.83–0.95 ms after (0.90–1.06 ms when the gather read all 3 × 3 march texels).

The footprint jitter and the clouds' own temporal pass cost nothing measurable: the `clouds-volumetric` horizon variant
(18) at 1920 × 1080 with TAA, three runs of 240 frames each, gave "volumetric clouds" 0.71–0.81 ms (mean 0.76) before
and 0.69–0.76 ms (mean 0.74) after.

## Testing

- **Unit tests** (`Tests/MainframeEngine.Tests/Rendering/CloudTests.cs`): `CloudField` (noise range, coverage remap,
  the shadow path, the low-sun clamp, the above-layer fade, the offset wrap, the baked field against the noise; no
  critical point on a grid: the noise's mean slope at the points of the scale grid and the half grid over half its mean
  slope anywhere, where value noise gave 0.003, `NoCriticalPointSitsOnAGrid`, issue #299), the
  `Sky` exports' round trip, the packed rows (off and on other sky types), the capture key's quantization, the
  `DayNightCycle`'s moon, the wind integration, the `cloudQuality` setting, which tier runs.
- **Render tests** (`Tests/MainframeEngine.RenderTests/CloudTests.cs`; the `clouds` scene in the Layer tier,
  `clouds-volumetric` in the Volumetric tier, 22 variants each): noon, sunset and night goldens per tier with colour
  checks (noon clouds brighter and whiter than the sky, sunset's R/B over 1.5 × noon's, moonlit clouds above the clear
  night and under a quarter of noon), coverage 0 against no clouds, the Layer tier hiding the layer from above and the
  march drawing it, inside the layer, the capture's re-bakes under drift, overcast dimming the sun and the ambient,
  shadows without shadow maps and on the moon, the volumetric fog under a cloud, the shader against `CloudField`, both
  tiers' shadows identical and their clouds in the same places, still frames converging, the distant clouds holding
  steady (`DistantCloudsHoldSteady`: the Demo's sky down to the horizon, still and panning 2°/s under a 40 m/s wind,
  without TAA; under 0.6 % of the sky may differ by more than 3 levels from the mean of its neighbouring frames, where
  it was 2.7 % before the footprint jitter), the march's texel grid not showing in the clouds' edges
  (`TheMarchGridDoesNotShow`: issue #297's small low cumulus from 150 m, variant 20, without TAA at 640 × 360; the share
  of the luminance's curvature on the pixel phases where a 4 × bilinear upsample bends, minus the other phases, must
  stay under 0.1: it was 0.44 before the reconstruction and is 0.002 after), the shadow's edges not pivoting on the
  scale grid (`ShadowEdgesDoNotPivotOnTheScaleGrid`: variant 21, top-down at a 60 m scale, about 480 grid points in the
  frame; the shadow's mean slope at their pixels must be over 0.4 × its mean slope: it was 0.016 with value noise,
  issue #299), and 0 B per frame in both tiers with
  coverage, wind and the cycle animating.

## Changes from the proposal

The proposal was `docs/design/future/volumetric-clouds.md` (PR #266). What changed:

- **The field is a baked noise at binding 12, not an R8G8 texture at binding 10.** Bindings 10–11 went to the
  screen-space reflections (#259). Phase 1 first computed the noise in the shaders; measured at 3024 × 1898 that cost
  milliseconds in the sky and in every lit pixel, so the noise is baked into a 512² `R16_UNORM` texture and read with
  one bilinear tap. Its single channel is the coverage noise: the Volumetric tier's detail comes from the fog's 3D noise,
  so the proposal's second (detail) channel was not needed.
- **Gradient noise on rotated lattices, not value noise (issue #299).** The first field was three octaves of value
  noise on aligned lattices (periods 8, 16 and 32). Value noise with a smoothstep fade has zero slope at every vertex
  of its lattice, and aligned octaves share the coarsest one's vertices, so the sum had a critical point at every
  point of the scale grid, its Hessian diagonal there: a saddle near the coverage threshold drew a gap between clouds
  as two straight, axis-aligned sides meeting at a point, fixed in the world (the City game's noon wedge at 900 m
  scale). Gradient noise has a random slope at its vertices, and rotated, shifted octaves share none. The baked texture
  meant only `CloudField` changed: the shaders sample it as before. Perlin–Worley stays for a game that asks for it.
- **Coverage remap.** `saturate((n − (1.1 − 1.2 c)) / 0.25)` instead of `saturate((n − (1 − c)) / c)`: the proposal's
  remap had a hard edge at low coverage and grew the clouds' edges with the coverage.
- **Six frame rows (816 bytes), not four (784).** The sun's and the moon's directions ride with their illuminance, so
  the march and the sky light the clouds without the lights block.
- **The moon's light is `Sky.CloudMoonIlluminance`,** which the `DayNightCycle` sets, not "the world's second
  directional light", which a scene could have for other reasons.
- **The capture writes per-slot camera blocks** when the cloud rows change, instead of one write at construction.
- **The march has no `R16F` cloud depth:** the temporal pass reprojects at a fixed 4 km. It first reused the fog's
  temporal pass; the clouds shimmered towards the horizon (every texel point-sampled one corner of its footprint, and the
  history was read 0.375 texel off its centres), so they got their own pass and the footprint jitter. The detail noise is the fog's 32³ volume, not a new 64³ one. The composite blends into the scene colour instead
  of writing a composite target and copying it back (measured: the copy and the scene read cost about 0.5 ms at
  3024 × 1898).
- **32 steps and 4 light taps,** not 48 and 6, measured against the 1.5 ms target.
- **No separate `clouds-above` scene:** the above, inside and top-down views are variants of `clouds` and
  `clouds-volumetric`.

## Known issues

- The atmosphere does not follow the camera's altitude: it is rendered at `Sky.AltitudeMeters` while the clouds use the
  camera's scene Y ([Sky → Known issues](sky.md#known-issues)).
- The screen-space light shafts (ADR 0160) see the Layer tier's clouds but not the Volumetric tier's.
- Light probes are baked for one sun and do not follow the clouds.
- One global coverage: no authored weather map (a storm front over one region).

Later, each on a game's request: a cloud shadow map rendered from the volume (the 3D detail in the shadows), clouds in
the light shafts' mask, a `CloudWeatherMap`.

## Related

- [Sky](sky.md) (ADR 0154, the capture ADR 0150), [Lighting → Day/night cycle](lighting.md#daynight-cycle) (ADR 0292),
  [Lighting → Fog](lighting.md#fog).
- [Post-processing → Volumetric fog](post-processing.md#volumetric-fog) (ADRs 0171, 0276), [Shadow system](shadow-system.md).
- Prior art: Hillaire 2016 ("Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite"), Schneider 2015 (the
  Nubis clouds of Horizon Zero Dawn), Unreal's `VolumetricCloud`.
