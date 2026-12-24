# Sky

## Purpose

Draws the background as a fullscreen triangle before any geometry. There are four types: procedural
gradient + sun, equirectangular panorama, cubemap, or a physical atmosphere ([below](#physical-sky-adr-0154)). In
a game the sky is the `Sky` of the [`SceneEnvironment`](camera-and-environment-of-entities.md#environment) (`Mode`, `Panorama`, `CubemapFaces` and the
procedural/sun/physical parameters below); the render server builds the matching `SkyEnvironment` on first use,
rebuilds it when the mode or images change, records its offscreen work (`Prepare`: the physical sky's LUTs) at the start
of `RenderOffscreen`, and draws it first in the main pass. See
[Scene graph & nodes](../engine/scene-graph-and-nodes.md#servers-and-render-nodes).
The sky also lights the world: it is captured into image-based lighting cubes ([below](#image-based-lighting),
[ADR 0150](../../memory/decisions/0150-pbr-shading-and-sky-ibl.md)) for PBR reflections and, optionally, ambient light.
Every sky type, the physical one included, is captured through its own fragment shader (without the sun disc).

## Key types

| Type | File | Constructor |
|---|---|---|
| `SkyEnvironment` | [Sky/SkyEnvironment.cs](../../MainframeEngine/Src/Rendering/Sky/SkyEnvironment.cs) | `protected`; `public class : IDisposable` |
| `SkyProcedural` | [Sky/SkyProcedural.cs](../../MainframeEngine/Src/Rendering/Sky/SkyProcedural.cs) | `(IRenderer)` |
| `SkyPanoramic` | [Sky/SkyPanoramic.cs](../../MainframeEngine/Src/Rendering/Sky/SkyPanoramic.cs) | `(IRenderer, string? panoramicPath)` |
| `SkyCubemap` | [Sky/SkyCubemap.cs](../../MainframeEngine/Src/Rendering/Sky/SkyCubemap.cs) | `(IRenderer, string[] facePaths)`, in +X −X +Y −Y +Z −Z order |
| `SkyPhysical` | [Sky/SkyPhysical.cs](../../MainframeEngine/Src/Rendering/Sky/SkyPhysical.cs) | `(IRenderer)`; `SunIntensity` 1, white `SunColor` |
| `SkyEnvironmentType` | [Sky/SkyEnvironmentType.cs](../../MainframeEngine/Src/Rendering/Sky/SkyEnvironmentType.cs) | `Procedural`, `Panoramic`, `Cubemap`, `Physical` |
| `PhysicalSkySettings` | [Sky/PhysicalSkySettings.cs](../../MainframeEngine/Src/Rendering/Sky/PhysicalSkySettings.cs) | record struct; `SkyEnvironment.Physical`, `Sky.PhysicalSettings` |
| `PhysicalSkyLuts`, `AtmosphereModel` | [Sky/](../../MainframeEngine/Src/Rendering/Sky/) | internal: the LUT passes; the CPU model (sun-disc colour, tests) |
| `SkyRadiance` (internal) | [Sky/SkyRadiance.cs](../../MainframeEngine/Src/Rendering/Sky/SkyRadiance.cs) | `(IVulkanContext)`; owned by the `SceneEnvironment` |
| `BrdfLut` (internal) | [Sky/BrdfLut.cs](../../MainframeEngine/Src/Rendering/Sky/BrdfLut.cs) | static: the split-sum table, computed on the CPU |

### Procedural parameters

| Property | Default |
|---|---|
| `SkyColor`, `HorizonColor`, `GroundColor` | gradient stops, sRGB: (0.18, 0.48, 0.87), (0.70, 0.85, 1.00), `SkyEnvironment.DefaultGroundColor` (0.42, 0.39, 0.35) |
| `SunDirection`, `SunColor` | normalize(0.3, 1, 0.5); (1.00, 0.95, 0.85) |
| `SunIntensity` | 20 |
| `SunAngularRadius` | 0.53° |
| `HorizonSharpness` | 6 |

## GPU resources

| Resource | Detail |
|---|---|
| Set 0 | The per-frame shared set (`FrameContext`): camera (`invProjection`, `invViewRotation`); `Draw(camera)` calls `EnsureCamera` |
| Set 1, binding 0 | `CombinedImageSampler` (Panoramic/Cubemap only), one shared set |
| Push constants | `SkyParams` (128 B, below) |
| Texture | `GpuTexture`, `R8G8B8A8Srgb` (decoded to linear by the sampler), 1 mip. Panoramic: 2D image. Cubemap: 6 layers, `CubeCompatible`, Cube view. Uploaded by the upload queue at the start of the next frame (no queue wait). |
| Sampler | Linear, ClampToEdge |
| Pipeline | No vertex input, no cull, **depth test/write off**, no blend, dynamic viewport and scissor, HDR scene pass; layout from `FrameContext.CreatePipelineLayout` |

### `SkyParams` (push constants, 128 B)

| Offset | Field |
|---|---|
| 0 | `vec4 skyColor` |
| 16 | `vec4 horizonColor` |
| 32 | `vec4 groundColor` |
| 48 | `vec4 sunDirection` |
| 64 | `vec4 sunColorIntensity` (rgb colour, a intensity) |
| 80 | `vec4 sun` (x = cos of angular radius, y = horizon sharpness, z = 1 in the lighting capture: no sun disk, w = view ray scale for `CustomFov`, 0 meaning 1) |
| 96 | `vec4 night` (physical only: rgb = night glow, a = stars energy, both × `NightFactor`) |
| 112 | `vec4 moon` (physical only: xyz = direction towards the moon, w = cos of its angular radius) |

The physical sky repacks the fields it does not use: `groundColor` is the moon disc's linear colour (w = 1 when a moon
is drawn) and `StarsRotation` (x, y, z, w) is in `skyColor.w`, `horizonColor.w`, `sunDirection.w` and `sun.y` (the
full list is in `Sky.Physical.vk.frag.slang`'s header). 128 bytes is Vulkan's guaranteed push-constant minimum and
`FrameContext.PushConstantSize`: the struct cannot grow further.

Colours are authored in sRGB and decoded to linear in the shader; the sun (`SunColor × SunIntensity`,
20 by default) is an HDR value that the tonemap rolls off instead of clipping
([Color pipeline](color-pipeline.md)).

The ground default is calibrated for exposure + ACES (like the ambient default): it displays as a muted earth
tone of about (95, 86, 74) at the default exposure. The pre-M3 default (0.15, 0.14, 0.13) fell into the
tonemap's toe and displayed as (15, 13, 11), a black void below the horizon. A unit test pins the displayed
range and that `Sky` (the scene resource) uses the same default.

## How it draws

```mermaid
sequenceDiagram
    participant G as Game.OnRenderMainPass
    participant S as SkyEnvironment
    participant GPU
    G->>S: Draw(camera)  (first, before geometry)
    S->>S: Frame.EnsureCamera(camera) (set 0, once per frame)
    S->>GPU: Y-flipped viewport, bind set 0 (+ set 1), push SkyParams, CmdDraw(3)
    GPU->>GPU: Sky.vk.vert emits fullscreen triangle (-1,-1) (3,-1) (-1,3), z = 0
    GPU->>GPU: frag: skyRay(ndc) = normalize(mat3(invViewRotation) · unproject(ndc)) (include/sky.slang)
```

**Custom field of view.** `Sky.CustomFov` (degrees, Godot's `Environment.sky_custom_fov`; 0 = the camera's) draws the
sky as if through another lens: `SkyEnvironment.Draw` pushes `sun.w = tan(CustomFov/2) / tan(cameraFov/2)` (from the
projection's `M22`; 1 for an orthographic camera) and `skyRay` scales the NDC by it before unprojecting. A fov-20 camera
with `CustomFov = 60` sees the slice of panorama a fov-60 camera sees, instead of one magnified three times. The
lighting capture pushes 0 and is unaffected (`SkyCustomFovTests`).

| Fragment shader | Technique |
|---|---|
| `Sky.Procedural.vk.frag` | Linear colours. Above horizon: `mix(horizon, sky, clamp(y·sharpness))`. Below: `mix(horizon, ground, clamp(−y·sharpness))` (inverted before M3: the ground colour sat at the horizon). Sun disc: `smoothstep` on `dot(dir, sunDir)` × color × intensity. |
| `Sky.Panoramic.vk.frag` | `u = atan(z, x)/2π + 0.5`, `v = 0.5 − asin(y)/π` |
| `Sky.Cubemap.vk.frag` | `texture(samplerCube, dir)` |
| `Sky.Physical.vk.frag` | the sky-view LUT at (`dir.y`, azimuth from the sun) × the sun's illuminance × π, plus the sun disc (below) |

## Physical sky (ADR 0154)

`Sky.Mode = Physical` (`SkyPhysical`) is a Hillaire 2020 atmosphere ("A Scalable and Production Ready Sky and Atmosphere
Rendering Technique", the model behind Unreal's SkyAtmosphere): Earth's 6360 km planet and 100 km atmosphere, Rayleigh
(8 km scale height), Mie (1.2 km) and an ozone layer (a 15 km tent at 25 km), in fragment passes (no compute).

### Parameters

Godot's `PhysicalSkyMaterial` names, on the `Sky` resource ("Physical" group) and in `PhysicalSkySettings`. The defaults
are Earth's: each coefficient scales Hillaire's Earth value by its ratio to Godot's default.

| Property | Default | Effect |
|---|---|---|
| `RayleighCoefficient` | 2 | Rayleigh scattering × value / 2 |
| `RayleighColor` | (0.3, 0.405, 0.6) | per channel, × colour / default |
| `MieCoefficient` | 0.005 | Mie scattering and extinction × value / 0.005 |
| `MieEccentricity` | 0.8 | the Cornette–Shanks phase's `g` (clamped to ±0.999) |
| `MieColor` | (0.69, 0.729, 0.812) | per channel, × colour / default |
| `Turbidity` | 10 | Mie density × value / 10 |
| `SunDiskScale` | 1 | the disc's angular radius is `SunAngularRadius × SunDiskScale` |
| `GroundColor` | the procedural default | shared with the procedural sky: the ground albedo (sRGB) below the horizon and in multiple scattering |
| `EnergyMultiplier` | 1 | multiplies the sky and the disc |
| `AltitudeMeters` | 300 | the camera's height above sea level (at least 1 m; the scene's Y is not added) |

**The sun** is the world's first `DirectionalLightSource` (towards its +Z axis, Godot's rule for sky shaders), with the light's
colour × `Energy` as the sun's illuminance; without one, `Sky.SunDirection` and `Sky.SunColor` at energy 1. The
procedural sky still uses only `Sky.Sun*` (unchanged). A light's colour is authored ([Forest decision
9](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md#decisions)) unless something tints it: `PhysicalSkySettings.SunTransmittance(direction)` gives the linear
fraction of sunlight that reaches the camera through the atmosphere (zero below the horizon), and
`DirectionalLightSource.SkyIlluminance` (xyz sRGB colour, w energy; null by default) replaces the light's colour × energy as
the sky's sun. A light whose colour already carries the transmittance sets `SkyIlluminance` to the untinted sunlight, so
the sky attenuates it once. `DayCycle` does exactly that ([Lighting → Day/night cycle](lighting.md#daynight-cycle),
[ADR 0292](../../memory/decisions/0292-day-night-cycle.md)).

**Units.** The engine's lights carry no 1/π (a white Lambert surface facing a sun of energy E has radiance E), so the
sky is the physical radiance per unit illuminance × π (`AtmosphereModel.RadianceScale`): it keeps the real ratio of
sky to sunlit ground. With the default exposure (1.3), a midday sky next to a `DirectionalLightSource` of energy 2 shows a
blue zenith of about (62, 100, 152) and a paler, brighter horizon over a sunlit mid-grey floor. The sun disc is
`illuminance × transmittance(camera → sun) × 2000` (`SunDiscRadiance`): far below the physical ≈ 46 000 so it never
overflows the half-float targets, and still white after the tonemap.

### Night

The physical sky renders nothing once the sun is well below the horizon, so it has night terms of its own, added to the
atmosphere in `Sky.Physical.vk.frag` and all off by default (`Sky`, "Night" group):

| Property | Default | Effect |
|---|---|---|
| `NightSkyColor` | (0.10, 0.18, 0.42) | the night glow's colour (sRGB): a uniform radiance that stands in for moonlit sky and airglow |
| `NightSkyEnergy` | 0 (off) | the glow's radiance. It is in the lighting capture, so ambient and reflections turn blue at night. Keep it low (0.05–0.2 at the default exposure): the sky should darken and keep its gradient, not read as a blue day |
| `StarsEnergy` | 0 (off) | the star field's brightness; stars fade out where the atmosphere is bright (`kStarFade`), so they appear after dusk |
| `MoonAngularRadius` | 1.2° | the moon disc (about 4.5 × the real moon) |
| `MoonDirection`, `MoonColor`, `StarsRotation`, `NightFactor` | runtime | set by `DayCycle`: the moon's direction and disc colour (zero = no moon), the stars' turn about the celestial pole, and 1 − daylight, which scales the glow and the stars (1 by default, so a sky without a cycle shows its night terms in full) |

Stars are a hashed field on an octahedral grid of 512² direction cells (a star in about 48 % of them), each a Gaussian
in true angle at least 0.75 px wide (up to 1.7 mrad) with its total brightness kept as it widens, so stars do not
shimmer as the camera turns. Stars and the moon disc are hidden by the planet and left out of the lighting capture (too
small to light anything, and noise in the bake); the glow goes in. The night terms ride in the 128-byte push constants
(`night`, `moon`, and fields the physical mode leaves unused; see [`SkyParams`](#skyparams-push-constants-128-b)).

### LUTs and passes

| LUT | Size, format | Rendered | Content |
|---|---|---|---|
| Transmittance | 256 × 64 `R16G16B16A16_SFLOAT` | when the atmosphere changes | `exp(−optical depth)` to the top, per (radius, zenith cosine), Bruneton's parameterization |
| Multiple scattering | 32 × 32 | with the transmittance | Hillaire's `Ψ = L₂ / (1 − f_ms)` per (sun zenith cosine, altitude), 64 directions looped per texel |
| Sky view | 192 × 108 | when the atmosphere, altitude or **sun elevation** changes | in-scattered radiance per view (zenith, azimuth from the sun), latitude-warped around the horizon; single scattering with the planet's shadow + `Ψ`, and the lit ground below the horizon |

Each LUT is a `RenderTarget` drawn with `Post/Fullscreen.vk.vert` and its fragment shader
(`Sky/AtmosphereTransmittance`, `AtmosphereMultiScattering`, `AtmosphereSkyView`; shared code in
`include/atmosphere.slang`), one render pass each, ended through `RenderTarget.End` and its barrier. `PhysicalSkyLuts`
compares the parameters with what it last rendered, so a still sun costs nothing per frame and a moving one one sky-view
pass (≈ 0.03 ms). Sun azimuth changes need no pass (the LUT is relative to the sun). `SkyEnvironment.Prepare(cb)` records
this with no render pass active; the render server calls it for the root world and for every sub-viewport world that
renders, at the start of `RenderOffscreen`. `Draw` draws nothing until the LUTs exist.

### Clouds (ADR 0297)

The physical sky has a cloud layer: `Sky.Clouds*` (off by default), lit by the sun and the moon, drifting on the wind
and shadowing every directional light. The Layer tier is drawn by `Sky.Physical.vk.frag` (`layerClouds`, a sheet at
the layer's middle on a sphere about the planet's centre); the Volumetric tier by `VolumetricCloudsEffect`. The capture
below always draws the Layer tier, so the ambient light and reflections follow the clouds. See [Clouds](clouds.md).

### Drawing the sky into another pass (sky captures)

`Sky.Physical.vk.frag` depends only on `skyRay(ndc)` (set 0's `invProjection`/`invViewRotation`), set 1 binding 0 (the
sky-view LUT, linear clamp) and `SkyParams`, never on the target's size, so a capture (an IBL cube face with a per-face
camera) draws it like the other types. The internal hooks: `SkyEnvironment.FragmentShaderPath` (with
`Sky/Sky.vk.vert`), `ResourceSetLayout` (set 1, or a null handle for the procedural sky), `CanDraw`, and
`BindResources(cb, layout)`, which binds set 1 and pushes `SkyParams` for a layout of set 0 + set 1 with the frame's push
range; call `Prepare` first in the frame. `SkyParams` for the physical sky: `skyColor.xy` = view radius and planet radius
(km), `horizonColor.rgb` = the sky scale (π × the sun's illuminance × `EnergyMultiplier`), `sunDirection.xyz`,
`sunColorIntensity.rgb` = the disc's radiance, `sun.x` = cos of the disc's radius.

Every sky shader ends with `applySkyFog(color, dir)` (`include/fog.slang`, included by `include/sky.slang`): with height
fog on, the horizon fades into the fog colour and the zenith keeps most of its colour; uniform fog leaves the sky clear
([Lighting → Fog](lighting.md#fog)).

## Image-based lighting

`SkyRadiance` turns the world's sky into lighting (G6.2-lite, [ADR 0150](../../memory/decisions/0150-pbr-shading-and-sky-ibl.md)).
The render server updates it in `RenderOffscreen`, before any view draws (`SceneEnvironment.UpdateSkyLighting`, root
world and every rendering sub-viewport world), when the world has a sky and `AmbientSource` is `Sky` or
`ReflectedLightSource` is not `Disabled` (the default `Background` reflects the sky).

| Step | Detail |
|---|---|
| Capture | The sky's own fragment shader renders into a `Sky.RadianceSize`² (default 128²) `R16G16B16A16_SFLOAT` cube, one face per pass, through a 90° camera per face: six set-0-compatible sets holding a `FrameData` each (`SkyRadiance.FaceView`, a unit test checks them against Vulkan's cube addressing), an empty lights block, and the sky's push constants with `sun.z = 1` (`SkyEnvironment.DrawCapture`). Any sky type works, including later ones, as long as its inputs are its push constants and set 1. No fog, no sun disk (the directional light lights with the sun; a sub-texel disk would flicker as it moves). |
| Mips | `vkCmdBlitImage` builds the captured cube's mip chain (one mip when the format cannot be blitted linearly). |
| Radiance | 6 mips (at 128: 128 … 4): mip m = perceptual roughness m / 5, GGX importance sampling with 128 samples per texel, reading the source mip whose texel matches each sample's solid angle (filtered importance sampling). Mip 0 copies the sky. `Sky/SkyPrefilter.vk.frag`. |
| Irradiance | 32² cube: 256 cosine-weighted samples, divided by π (an ambient colour per normal). `Sky/SkyIrradiance.vk.frag`. |
| BRDF LUT | `BrdfLut`: 64² `R16G16_SFLOAT` split-sum scale and bias, 256 GGX samples per texel, computed on the CPU once per process and uploaded by `FrameContext`. Unit-tested against a numerical integral. |

Every pass is a fullscreen triangle (`Post/Fullscreen.vk.vert`) in one colour-only render pass; explicit barriers do
every layout change, and the first waits for earlier frames' sampling, so the cubes are rewritten in place.

**When.** A bake runs when the sky changes: another `SkyEnvironment` (mode or images), or other push constants
(`SkyEnvironment.CaptureParams`: colours, sun direction, …). With `Sky.ProcessMode` `Automatic` (default) parameter
changes re-bake at most every `SkyRadiance.MinFramesBetweenBakes` (4) frames, so a moving sun costs a bake every few
frames; `RealTime` re-bakes every frame the sky changes (pair it with a small `RadianceSize`). A still sky bakes once.

**Size.** `Sky.RadianceSize` (Godot's `radiance_size`: 32, 64, 128, 256, 512 or 1024 pixels per face, default 128; Godot's
default is 256) sizes the source and radiance cubes; changing it rebuilds the world's `SkyRadiance` on the next frame.

**HDR panoramas (G6.2).** A `Sky.Panorama` ending in `.hdr` (Radiance RGBE) decodes through StbImageSharp's float path
(`HdrImage.DecodeHalf`) into an `R16G16B16A16_SFLOAT` image instead of the sRGB `R8G8B8A8` one, so a sun of radiance 60 in
the file lights and reflects at 60. LDR panoramas still work. Render test: `pbr-ibl-hdr`.

**Binding.** Set 0 (`FrameContext`), per frame slot and view: b2 radiance cube array (cube 0 the sky; a world with
[reflection probes](reflection-probes.md) binds their atlas, whose cube 0 is a copy of the sky's, ADR 0307), b3 irradiance cube, b4 BRDF LUT, one
linear mipmapped clamp sampler. Before each view's `Begin` the render server sets `FrameContext.EnvironmentMaps` to its
world's captured cubes (or null: a black 1×1 cube); the set is rewritten only when that changes. The lights UBO tells
the shaders what to use (`ambientColor.w` = `AmbientEnergy`, `cameraPosition.w` = flags; [Lighting](lighting.md#lights-ubo)).
Shader helpers (`include/environment.slang`): `iblDiffuse(N)`, `iblSpecular(R, roughness)`, `iblBrdf(N·V, roughness)`.

| `SceneEnvironment` property | Default | Effect |
|---|---|---|
| `AmbientSource` | `Color` | `Color`: `AmbientColor`; `Sky`: the sky's irradiance (Blinn-Phong and PBR) |
| `AmbientEnergy` | 1 | Scales the ambient light, colour or sky |
| `ReflectedLightSource` | `Background` | `Background`/`Sky`: PBR reflections from the sky (a uniform ambient-colour environment without one); `Disabled`: none |

## Invariants

- Draw the sky **first** in the main pass. It does not write depth.
- A physical sky's `Prepare` runs before any pass that draws it, outside a render pass (the render server does it).
- The sky needs an `IVulkanContext`. With any other renderer, the constructor and `Dispose` silently
  do nothing.

## Testing

The `pbr` render scene (golden) checks that the sky was captured and how often it re-bakes with a still and a turning
sun; the turning-sun run is an allocation gate. `fog` (golden) covers the sky's horizon fog.

The `sky-grid` render scene draws only the procedural sky and the grid; the test recomputes every pixel's sky
colour on the CPU (`SkyGridReference`: `skyRay`, gradient, sun, exposure, ACES, sRGB encode) and requires all
pixels more than 2 px from a projected grid line to match within ±3 — above the horizon, in the
horizon-to-ground gradient and in the plain ground — on every driver ([Testing](../tools/testing.md#render-tests)).
This would catch a wrong ray, NaN/Inf, a uniform/push-constant layout mismatch or an encoding difference.

The physical sky (ADR 0154): `PhysicalSkyAtNoonAndSunsetMatchesGoldens` renders `sky-physical` (a floor, a box and a
`DirectionalLightSource` of energy 2 as the sun) at noon and at sunset; besides the goldens it checks a blue zenith with a
paler, brighter horizon at noon and an orange horizon under a darker sky at sunset, and the scene self-checks that the
atmosphere LUTs rendered once and the sky view once for a still sun. `sky-physical --count 2` (a sun that moves every
frame, with auto exposure, glow and FXAA) is an allocation gate (0 B). Unit tests (`SkyAndPostSettingsTests`) cover the
Godot defaults and their scaling, `AtmosphereModel`'s zenith transmittance against Earth's optical depths, a red sunset
transmittance, a blue single-scattered zenith and an orange sunset glow, normalized phase functions, and the `Sky`
exports' round trip; `SunTransmittanceTests` and `SkyNightParamsTests` cover the public transmittance, `SkyIlluminance`
and the night parameters' packing.

The day/night cycle ([ADR 0292](../../memory/decisions/0292-day-night-cycle.md)): `DayNightTests` renders `day-night`
(a `DayCycle` at latitude 40 on day 172 over boxes and a grey ground, a low night glow and stars, sky ambient and
aerial-perspective fog, a fixed exposure) at noon, at sunset (19.25 h, the sun 1.7° up) and at night (3 h, the moon 49°
up in frame) against goldens; it checks that the lit ground's R/B at sunset is over 1.5 × noon's, and that the night is
blue (mean B > mean R), readable (mean luminance > 0.03) and under a quarter of noon's luminance. `day-night --count 3`
(a day every 2 s: the sun steps every frame) is an allocation gate (0 B).

## Known issues

- One capture per `SceneEnvironment` (a `Sky` shared by two worlds is baked twice). The bake runs whole in one frame.
- The radiance cube defaults to 128²: mirror-like metals show a soft sky unless `RadianceSize` is raised. EXR panoramas
  need a new dependency (not supported); `.hdr` and LDR images are.

- Cubemap faces must be square and equal-sized (checked); a Panoramic or Cubemap sky without paths throws.
- The panorama is sampled without mips (the longitude seam would select the smallest mip).
- Physical sky: the camera's scene height does not change the atmosphere (`AltitudeMeters` is fixed); the
  sky-view LUT's horizon row blends sky and ground in a thin band (Hillaire's parameterization).
- Stars are capped at 1.7 mrad: where a pixel is wider than 2.3 mrad (a wide field of view at a low resolution, such as
  the 640 × 480 render tests at 80°) they are narrower than 0.75 px and dimmer, so `StarsEnergy` needs raising there.
- The moon is a plain disc, full every night (no phase or texture); it moves 12 h behind the sun on the sun's path.

## Related docs

[Cameras & input](../input/cameras-and-input.md) · [Coordinate conventions](../math/coordinate-conventions.md) ·
[Color pipeline](color-pipeline.md) · [GPU resources](gpu-resources.md)
