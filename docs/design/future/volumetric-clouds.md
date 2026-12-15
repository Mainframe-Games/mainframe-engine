# Proposal: Clouds and cloud shadows on the physical sky

**Status:** draft (awaiting owner review)
**Milestone:** none yet (owner places it; proposed: a G6.7 row under Rendering)

## Problem

The physical sky (`Sky.Mode = Physical`, [ADR 0154](../../../memory/decisions/0154-physical-sky-fxaa-auto-exposure.md)) has no clouds:
[Sky → Known issues](../sky.md#known-issues) says so, and nothing in the 1.2.2 API (`Sky`, `WorldEnvironment`, the
volumetric fog) can stand in for them. Volumetric clouds, and the shadows they cast on the ground as they move, are one
of the things that most make an outdoor scene read as real. This is truest from a high strategy camera, where the sky
and the ground under it fill the frame.

Who needs it: Walkaway (`Mainframe-Games/solarpunk-colonysim`, its issue #12; engine issue #257). It runs the physical
sky with a day/night cycle ([ADR 0292](../../../memory/decisions/0292-day-night-cycle.md)) over a tropical
archipelago, and the sky is cloudless at every hour. Its storm (`Colony.StormRaging`) can only thicken the fog and dim
the sun. The game cannot bring in clouds or overcast.

### What the issue says, checked against the code

| Claim | In the code |
|---|---|
| No clouds; nothing in 1.2.2 covers them | True. `v1.2.2` is the latest tag; `sky.md` lists "Physical sky: no clouds" as a known issue. |
| The volumetric fog already ray-marches at low resolution with temporal reprojection | True, and its pass structure (march, temporal, composite; `PostTargetPool` targets and histories) can be reused. Its march cannot: it reaches `VolumetricFogLength` (64 m) with steps that crowd towards the camera. Clouds sit 1–4 km away in a shell. |
| Reuse `WorldEnvironment.Wind*` | Partly. `WindDirection` exists. `WindStrength` is a unitless foliage-sway amount (0..4), not a speed, and there is no `WindSpeed`. A cloud offset of `time × speed` would also jump whenever a game changed the speed. Clouds need a speed in m/s and an offset integrated over time. |
| Clouds go into the sky's radiance and irradiance | Possible, but not by the obvious route. The capture (`SkyRadiance`) runs only the sky's fragment shader, and `SkyParams` is full at 128 B ("the struct cannot grow further"). Cloud parameters must therefore come from set 0 (`FrameData` plus a new binding), which the six capture sets must also carry. They must also join the re-bake key: today only `SkyEnvironment.CaptureParams` (the push constants) triggers a bake. |
| "Lit correctly … under moonlight" | The capture's lights block is empty, and `SkyParams` carries the moon's direction and disc colour but not its illuminance. Cloud lighting in the sky shader needs both lights' illuminance passed in. |
| Cloud shadows "multiplied into the sun's shadow term" | Not into `dirShadow`. The lit shaders call `dirShadow` only when the view has shadow maps (`lights.counts.w == 0`), and the result is then scaled by the light's `ShadowOpacity`. A cloud shadow must be its own factor, applied with or without shadow maps, to the moon too, and in every path that lights with a directional light: `lights.slang` (both loops), `foliage_lighting.slang`, `water.slang` and the volumetric fog march. |
| "A top-down cloud-density texture over the camera" | Not needed at first. The cloud field is a tiling, world-anchored 2D noise shaped by `Coverage`, so the shadow can be computed in the lit shaders from the same function the sky uses (one texture tap per directional light). A shadow map rendered from the full volume is a later refinement (phase 3). |
| Visible "from 2000 m up" | The clouds can be, because they use the camera's scene Y. The atmosphere cannot: it is rendered at `Sky.AltitudeMeters` (300 m), and the camera's height does not change it ([Sky → Known issues](../sky.md#known-issues)). This proposal leaves that unchanged (an open question). |

An aside, not about clouds: [Post-processing → Scene textures](../post-processing.md#scene-textures) still says scene
depth "1 = far". Since [ADR 0288](../../../memory/decisions/0288-reversed-z.md) the far plane is 0
(`include/depth.slang`). The cloud passes use `isSky`/`linearDepthFrom` from `depth.slang`.

## Goals

- A cloud layer on the physical sky whose `Coverage` the game can animate from fair weather (0) to overcast (1).
- Ambient light and reflections follow the clouds: they go into the sky's lighting capture.
- The sun follows them too: cloud shadows on every lit surface, moving with the wind.
- Clouds lit by the sun at noon and at sunset, and by the moon at night, with the same inputs `DayNightCycle` drives.
- Two tiers with the same knobs:
  - **Layer**: a 2D layer drawn by the sky shader. It is cheap, it is the low-end fallback, and it ships first.
  - **Volumetric**: a low-resolution ray march with temporal reprojection. It works from the ground, inside the layer
    and from 2000 m above it.
- A documented cost on the reference machine (MacBook Pro M5, 3024 × 1898).
- 0 B of managed allocation per frame.

## Non-goals

- Clouds on the procedural, panoramic and cubemap skies. Only the physical sky has the atmosphere and the sun and moon
  inputs that light them. On other sky types the cloud settings are ignored.
- An atmosphere that follows the camera's altitude (`AltitudeMeters` stays fixed; see Open questions).
- Authored weather maps, so that a storm front sits over one region. `Coverage` is global; a `CloudWeatherMap` texture
  is a later hook, added when a game asks for it.
- Rain, lightning, cloud types (cumulus/stratus/cirrus as separate layers), multiple layers.
- Clouds occluding the screen-space light shafts (ADR 0160). The shafts read the sky. In the Layer tier they see the
  clouds; in the Volumetric tier they do not (phase 3).
- Light probes under moving clouds. Probes are baked for one sun, as with the day/night cycle.
- A compute path. The passes are fragment passes like the fog and the atmosphere LUTs, so MoltenVK and lavapipe behave
  as they do today.

## Design

### From a game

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

// The storm rolls in: Walkaway's Colony.StormRaging
sky.CloudCoverage = MathF.Min(1f, sky.CloudCoverage + delta * 0.1f);
```

Every setting is a flat export on `Sky`, in a "Clouds" group, beside the "Night" group:

| Property | Default | Effect |
|---|---|---|
| `CloudsEnabled` | false | Off by default, so no golden moves. Ignored unless `Mode` is `Physical`. |
| `CloudCoverage` | 0.4 | The fraction of the sky the layer covers: the noise is remapped as `saturate((n − (1 − c)) / c)`. 0 draws nothing; 1 is a closed overcast. |
| `CloudDensity` | 0.02 | Extinction per metre at full local density. 1500 m at 0.02 is an optical depth of 30, so thick clouds are opaque. |
| `CloudBaseHeight` | 1500 m | The world Y of the layer's bottom (the scene's Y, not `AltitudeMeters`). |
| `CloudThickness` | 1500 m | The layer's depth. The Layer tier draws a sheet at its middle. |
| `CloudScale` | 4000 m | The size of the coverage noise's features (its period is 8 ×, so 32 km before it repeats). |
| `CloudWindSpeed` | 10 m/s | How fast the layer drifts along `WorldEnvironment.WindDirection`, projected onto XZ. |
| `CloudShadowStrength` | 1 | How much the clouds shadow directional lights (0 = no shadows, the clouds still draw). |
| `CloudOffset` | runtime | The integrated drift (XZ, m). `WorldEnvironment.OnProcess` adds `direction × CloudWindSpeed × delta`, so it pauses with the tree and follows `TimeScale`. Tests and cutscenes set it. |

The tier is a project setting, like the volumetric fog's ([ADR 0276](../../../memory/decisions/0276-volumetric-fog-quality-tier.md)):
`rendering.cloudQuality` (`RenderServer.CloudQuality`):

- `Volumetric` (default once phase 2 ships);
- `Layer` (the 2D tier, and the only one in phase 1).

A game changes the tier, not its scenes.

### The cloud field (shared by every tier)

The layer has one definition, in a new `include/clouds.slang` with a C# mirror, `CloudField`, for unit tests and the
CPU:

- **Weather noise.** A tiling 2D texture, 256² `R8G8_UNORM`:
  - r is the coverage noise (Perlin–Worley FBM);
  - g is a detail octave.

  It is generated on the CPU once per process, deterministically, like the volumetric fog's 32³ noise volume. It is
  uploaded through `IVulkanContext.Uploads` and bound at **set 0, binding 10** (`FrameContext.CloudNoiseBinding`), with
  a linear, repeat sampler.
- **Density** at a world XZ: `coverage(noise((xz − CloudOffset) / CloudScale))`, from 0 to 1. Times `CloudDensity`, it
  is extinction per metre. The Volumetric tier multiplies in a height profile and 3D detail (below).
- **Shadow** of a directional light L at a world point p:
  1. Follow L from p to the middle of the layer: `xz = p.xz + L.xz × (mid − p.y) / max(L.y, 0.05)`.
  2. Take the density there.
  3. `T = exp(−density × CloudDensity × CloudThickness / max(L.y, 0.05))`.
  4. `shadow = lerp(1, T, CloudShadowStrength)`, fading to 1 for points above the layer.

  This costs one tap, and it works for the sun and for the moon.
- **`FrameData`** grows by four `float4`s (720 → 784 bytes, std140):
  - `cloudLayer` = base, thickness, coverage, density (all 0 = off);
  - `cloudField` = offset xy, 1 / scale, shadow strength;
  - `cloudLight` = the clouds' sun illuminance rgb, w = 1 in the Volumetric tier;
  - `cloudMoon` = the clouds' moon illuminance rgb, w unused.

  The render server fills them from the view's world in `WorldEnvironment.GetFrameEnvironment`, next to the fog and
  wind:
  - sun = `SkyIlluminance` × `PhysicalSkySettings.SunTransmittance(sunDirection)`;
  - moon = the world's second directional light's colour × energy when a `DayNightCycle` owns it, else 0.

  The packing is the plan's to fix.

### Phase 1: the Layer tier, cloud shadows, the lighting capture

**Drawing.** `Sky.Physical.vk.frag` intersects the view ray with a sphere at the layer's middle height. The sphere is
centred on the planet (`skyColor.y`, the planet radius), so the layer curves down to the horizon instead of meeting it
at infinity. At the hit it computes:

- **Opacity.** `1 − exp(−optical depth along the view ray)`, using the cloud field.
- **Light.** The sun (`cloudLight`) × a two-lobe Henyey–Greenstein phase × a self-shadow term. The self-shadow is a
  second tap of the field, offset towards the sun. Plus the moon (`cloudMoon`) the same way. Plus ambient: the sky-view
  LUT's zenith radiance × the sky scale, plus the night glow (`night.rgb`).
- **Distance.** The cloud fades into the sky-view LUT's radiance in its own direction, so far clouds take the
  horizon's colour.

The result is `sky × T + cloud`, before the sun disc, which the clouds then dim, and before `applySkyFog`. With the
camera above the layer's middle, the Layer tier draws no clouds (they would be under the ground's geometry). That is
phase 2's job, and phase 1 documents it.

**Shadows.** `cloudShadow(worldPos, L)` multiplies every directional light's contribution. It is applied after the
`ShadowOpacity` lerp and outside the `shadowsOn` test, in:

- `lights.slang` (both loops);
- `foliage_lighting.slang`;
- `water.slang` (`waterLights` and `waterDiffuseLight` through `sunShadow`);
- `Post/VolumetricFogMarch` (`sunVisibility` × the cloud shadow, so shafts dim under a cloud).

Surface shaders (ADR 0237) get it through `mainframe.spatial`, which lights through `lights.slang`. With
`cloudLayer` all zero the function returns 1 before its tap.

**Lighting capture.** `SkyRadiance`'s six capture sets are set-0-compatible:

- they get binding 10, written once;
- their `FrameData` cloud fields are rewritten before a bake that changes them (today the six blocks are written once,
  at construction, camera at the origin).

The bake key becomes `CaptureParams` plus a `CloudCaptureKey`: coverage, density, base, thickness, the lights' cloud
illuminance, and `CloudOffset` quantized to `CloudScale / 16`. So:

- a drifting layer re-bakes about every 250 m of drift (25 s at 10 m/s);
- an animated coverage re-bakes at most every `MinFramesBetweenBakes` (4) frames, as a moving sun does;
- with `AmbientSource = Sky`, overcast darkens and greys the ambient, and reflections (water, metals) show the clouds.

**Wind.** `WorldEnvironment.OnProcess` integrates `CloudOffset` while the clouds are enabled. Its direction is
`WindDirection`'s XZ, normalized; a vertical wind means no drift.

### Phase 2: the Volumetric tier

`VolumetricCloudsEffect` is a `BeforeTonemap` `PostEffect`:

- order `PostEffectOrder.VolumetricClouds` = 40, before the volumetric fog (50): clouds are far, fog near;
- `Needs = None`: it reads the scene pass's depth, as the fog does;
- enabled when the root world's sky is physical with `CloudsEnabled`, and `CloudQuality` is `Volumetric`;
- the sky shader then skips its layer (`cloudLight.w` = 1), but the capture keeps drawing the Layer tier: cheap, and the
  ambient it gives is close enough;
- it is timed by its GPU zone "volumetric clouds" (`RenderServer.VolumetricCloudsGpuMilliseconds`, like the fog's).

The passes follow the fog's structure (`Post/VolumetricClouds*.vk.frag.slang`, sets as in the fog: set 0 the view's
frame set, set 2 the scene depth and a 64³ detail noise volume):

| Pass | Target | What |
|---|---|---|
| March | `volumetric clouds march`, ¼ res, `RGBA16F` + an `R16F` cloud depth | See the bullets below this table. |
| Temporal | history pair, ¼ res | Reprojects each texel by its cloud depth, not the scene depth (the clouds are the surface that moves), through `prevViewProjection`. Clips to the 3 × 3 variance box and blends 0.9. |
| Composite | `volumetric clouds composite`, full | A depth-aware upsample of `colour · T + in-scatter`. It fogs the in-scatter at the cloud depth with `include/fog.slang`'s aerial perspective, so distant clouds fade like the hills. Then `CopyToSceneColor`. |

The march, per texel:

- **The ray.** From the camera to whichever is nearer: the scene's depth or the layer's far exit. It works in all three
  cases: the camera below the shell, inside it, or above it. 48 steps between the shell's entry and exit, jittered by
  interleaved gradient noise that rotates each frame.
- **Density.** The cloud field × a height profile (rounded bottom, anvil-free top) × eroding 3D detail noise. Empty
  space is skipped at the 2D field's resolution.
- **Light.** Six cone taps towards the sun and the moon (Beer–Powder) for the sun, the moon and the ambient (the
  sky-view LUT's zenith).
- **Output.** rgb = in-scatter, a = transmittance, and the transmittance-weighted mean depth.

A `Medium` quality (fewer steps, ⅛ res) is left to the plan if the cost table says it is needed. The shadow stays the
2D field's (phase 1): it matches the volume's coverage, but not its detail.

### Phase 3 (later, each on a game's request)

- A cloud shadow map rendered from the volume: top-down optical depth, 512² over the camera, refreshed in slices. It
  replaces the 2D shadow's tap where the detail shows.
- Clouds that occlude the screen-space light shafts' mask in the Volumetric tier.
- `CloudWeatherMap`: a game-authored coverage texture over a world rectangle.

### Frame order

- **Phase 1** adds no pass. The layer is in the sky draw (step 6, `RenderMain`, first) and in the capture
  (`RenderOffscreen`); the shadow is in the lit shaders.
- **Phase 2** adds three passes at the head of the `BeforeTonemap` stage (step 7), at render resolution, before the fog
  and TAA. TAA then smooths the edges they upsample.

## Scenarios

Phase 1 (Layer tier, shadows, capture):

- Given a scene with no `CloudsEnabled` (the default), when it renders, then every existing golden is unchanged and the
  packed cloud fields are zero. Test: the render suite, `CloudSettingsTests.DefaultsAreOffAndPackZero`.
- Given `CloudsEnabled` on a procedural sky, when the frame environment is packed, then the cloud fields are zero (no
  layer, no shadow). Test: `CloudSettingsTests.OnlyThePhysicalSkyPacksClouds`.
- Given a physical sky with clouds at coverage 0, when the `clouds` scene renders at noon, then the frame matches the
  cloudless frame within ±1 code. Test: `CloudLayerTests.ZeroCoverageMatchesTheClearSky`.
- Given coverage 0.5 and a `DayNightCycle` at noon, sunset (19.25 h) and night (3 h, moon up), when `clouds` renders
  from the ground, then:
  - it matches its goldens;
  - noon's cloud pixels are brighter and less saturated than the clear sky around them;
  - sunset's cloud R/B is over 1.5 × noon's;
  - at night the clouds are lit by the moon: mean luminance above the clear night's sky, and under a quarter of noon's.

  Test: `CloudLayerTests.NoonSunsetAndMoonlightMatchGoldens`.
- Given a box on a ground plane under a noon sun with `AmbientSource = Sky`, when coverage goes from 0 to 1, then:
  - the sunlit ground's luminance drops below 15 % of the clear value;
  - the box's shaded side is greyer (lower saturation) than at coverage 0;
  - the capture re-baked.

  Test: `CloudShadowTests.OvercastDimsTheSunAndTheAmbient`.
- Given a view with shadows off (`RenderServer.ShadowsEnabled = false`) and a sun with `ShadowOpacity` 0, when coverage
  is 1, then the ground is still shadowed by the clouds. Test: `CloudShadowTests.AppliesWithoutShadowMaps`.
- Given the night of a `DayNightCycle` (the moon is the shadowed light), when coverage is 1, then the moonlit ground is
  darker than at coverage 0. Test: `CloudShadowTests.MoonlightIsShadowed`.
- Given volumetric fog and a sunlit ground, when a cloud covers the sun, then the fog's in-scatter under it drops. Test:
  `CloudShadowTests.VolumetricFogTakesTheCloudShadow`.
- Given `CloudWindSpeed` 20 and `WindDirection` (1, 0, 0), when the tree advances 10 s, then `CloudOffset` moved 200 m
  along +X. When the tree is paused, it does not move, and a speed change mid-way moves it continuously (no jump). Test:
  `CloudMotionTests.OffsetIntegratesTheWindAndPausesWithTheTree`.
- Given a point and a sun direction, when `CloudField.Shadow` runs on the CPU, then it equals the shadow the `clouds`
  scene draws at that point's pixel, within ±2 codes. This keeps `clouds.slang` and its C# mirror in step. Test:
  `CloudShadowTests.ShaderMatchesCloudField`.
- Given a drifting layer, when 300 frames render at 60 fps and 10 m/s, then the capture re-bakes once per 250 m of
  drift (once or twice) and not every frame. Test: `CloudLayerTests.DriftRebakesTheCaptureSparingly`.
- Given the camera above the layer's middle in the Layer tier, when `clouds` renders, then the sky shows no layer and the
  ground keeps its cloud shadows. Test: `CloudLayerTests.LayerTierHidesTheLayerFromAbove`.

Phase 2 (Volumetric tier):

- Given coverage 0.5 and `CloudQuality = Volumetric`, when `clouds-volumetric` renders from the ground at noon, sunset
  and night, then it matches its goldens with phase 1's colour checks. Test:
  `VolumetricCloudsTests.NoonSunsetAndMoonlightMatchGoldens`.
- Given the camera 2000 m above the layer's top, looking 45° down at an island with a tower that rises through the
  layer, when it renders, then:
  - clouds cover the ground between them and the camera;
  - the tower's top above the clouds is not covered;
  - the ground shows through the gaps.

  Test: `VolumetricCloudsTests.AboveTheLayerCompositesOverTheGround`.
- Given the camera inside the layer, when it renders, then the view is fogged by the cloud with no seam at the shell's
  edges. Test: `VolumetricCloudsTests.InsideTheLayer`.
- Given a still camera, when frames 60–62 render, then they differ by under 0.5 codes (temporal convergence). Test:
  `VolumetricCloudsTests.StillFramesConverge`.
- Given the same scene in each tier at coverage 0.5, when both render at noon, then the mean sky luminance agrees within
  20 % and the ground's cloud shadows are identical (one field). Test: `CloudQualityTests.TiersShareTheField`.
- Given `rendering.cloudQuality` in `project.mfproj`, when it loads and saves, then the value round-trips and an
  unknown value falls back to `Volumetric` with a warning. Test: `ProjectSettingsTests.CloudQualityRoundTrips`.

## Testing

- **Render tests** (goldens on `moltenvk` and `lavapipe`):
  - `clouds` (phase 1): a floor, a box and a `DayNightCycle` at three hours, with a fixed `CloudOffset` and exposure;
  - `clouds-volumetric` and `clouds-above` (phase 2).

  The scene self-checks must hold at the Mac's 640 × 480 and CI's 320 × 240. The noise is generated
  deterministically, so lavapipe and MoltenVK differ only by driver.
- **Validation gate:** every new pass and binding is clean under the validation layers.
- **Allocation gates (0 B):**
  - `clouds --count 2`: coverage animating 0 → 1 every frame, the wind drifting, a `DayNightCycle` stepping every frame;
  - `clouds-volumetric --count 2` (phase 2).
- **Unit tests:**
  - `CloudField` (remap, shadow path, the low-sun clamp, above-layer fade);
  - the `Sky` exports' round trip (`SkyAndPostSettingsTests`);
  - the `FrameData` size and offsets against `frame.slang`;
  - the capture key's quantization.
- **Benchmark and cost target** (the reference machine, MacBook Pro M5, 3024 × 1898, quiet; GPU zones, p50 of 600
  frames):

| Tier | Target | Measured by |
|---|---|---|
| Layer: the sky pass's added cost | ≤ 0.10 ms | the sky pass with clouds on minus off, `clouds` at native size |
| Cloud shadow in the lit shaders | ≤ 0.10 ms of the scene pass | the Forest bench (`forest-bench`, showcase repo) with clouds on and off |
| Capture re-bake | unchanged per bake; no more often than a moving sun | `SkyRadiance.BakeCount` |
| Volumetric (three passes) | ≤ 1.5 ms (stretch 1.0 ms) | `RenderServer.VolumetricCloudsGpuMilliseconds` |

  For scale: the volumetric fog's three passes measure about 0.7 ms quiet at 1920 × 1080 ([ADR 0171](../../../memory/decisions/0171-volumetric-fog.md#consequences)).
  The cloud march at ¼ of 3024 × 1898 covers about a third of the fog's ½-res texels at 1080p, with twice its steps.

## Human checklist

- [ ] On the M5 at native resolution: clouds from the ground and from 2000 m at noon, sunset and night look like
      clouds (no visible tiling of the noise from altitude, no seam at the horizon, no banding at the layer's edge).
- [ ] Walkaway's storm: coverage animated to 1 reads as overcast (sun gone, ambient grey), and back.
- [ ] Shadows sliding over the ground at the default wind feel right for a strategy camera.
- [ ] No visible pop when the capture re-bakes after drift (reflections in water and metals).
- [ ] Volumetric tier: no ghosting or smearing behind fast camera turns; edges over geometry hold under TAA.

## Task list

- [ ] **Phase 1 — Layer tier and cloud shadows** (the first shippable slice):
  - `Sky` cloud exports, `CloudOffset` integration in `WorldEnvironment`;
  - `CloudField` and `include/clouds.slang`;
  - the weather noise at set 0 binding 10;
  - `FrameData` fields;
  - the layer in `Sky.Physical.vk.frag`;
  - `cloudShadow` in every directional light path and the fog march;
  - the capture sets and the bake key;
  - the `clouds` render scene and its gates;
  - `docs/design/sky.md` and `lighting.md` sections;
  - a Demo scene with a coverage slider.
- [ ] **Phase 2 — Volumetric tier**:
  - `VolumetricCloudsEffect` with its three passes and the detail noise volume;
  - `rendering.cloudQuality` and `RenderServer.CloudQuality`;
  - the `clouds-volumetric` and `clouds-above` scenes;
  - the cost table measured on the reference machine and written into the design doc;
  - the ADR recording the tiers and the cost.
- [ ] **Phase 3 — on request**: the volume shadow map, the light shafts' mask, `CloudWeatherMap`.

## Open questions

All for the owner.

- **API shape.** Flat `Cloud*` exports on `Sky`, as proposed (like the Night group), or a `VolumetricClouds` resource on
  `WorldEnvironment` that a game can swap as a preset (fair, storm)?
- **Wind.** Reuse `WindDirection` (the foliage's) with a new `CloudWindSpeed`, as proposed, or give the clouds their
  own direction, since upper-level wind often differs from the wind at the ground?
- **The atmosphere's altitude.** Should the atmosphere follow the camera's height for a 2000 m camera (today
  `AltitudeMeters` is fixed)? This proposal leaves it as is; it could be its own issue.
- **The tier default.** `Volumetric` on desktop once phase 2 ships, as proposed? Should Walkaway's strategy camera
  default to `Layer` if the cost target is missed?
- **The cost target.** Is 1.5 ms for the Volumetric tier at 3024 × 1898 acceptable in Walkaway's frame budget, or is
  the target lower (and a `Medium` tier part of phase 2)?
- **Moonlight.** Clouds lit by the cycle's stylized moon (brighter and bluer than real), as proposed, or a separate
  cloud moon energy?
- **Milestone.** A G6.7 row under Rendering, as proposed, or under World building?

## Related

- Engine issue #257; Walkaway: `Mainframe-Games/solarpunk-colonysim#12`.
- [Sky](../sky.md) (ADR 0154, the capture ADR 0150), [Lighting → Day/night cycle](../lighting.md#daynight-cycle)
  (ADR 0292), [Lighting → Fog](../lighting.md#fog).
- [Post-processing → Volumetric fog](../post-processing.md#volumetric-fog) (ADRs 0171, 0276),
  [Shadow system](../shadow-system.md).
- [Color pipeline](../color-pipeline.md), [Coordinate conventions → depth](../coordinate-conventions.md#depth) (ADR 0288).
- Prior art: Hillaire 2016 ("Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite"), Schneider 2015 (the
  Nubis clouds of Horizon Zero Dawn), Unreal's `VolumetricCloud`.
