# Lighting

## Purpose

CPU-side light descriptions plus a fixed-size uniform layout consumed by lit shaders (meshes and
Spine). The lighting model is forward Blinn-Phong with shadow attenuation, or PBR (Cook-Torrance GGX + Lambert,
[ADR 0150](../../memory/decisions/0150-pbr-shading-and-sky-ibl.md)) for `ShadingMode.Pbr` materials, with ambient light
and reflections from the sky's image-based lighting (occluded, and joined by baked bounce light, where a
[light probe volume](#light-probes) is baked), and distance + height fog. In scenes, lights are nodes
(`DirectionalLight3D`, `OmniLight3D`, `SpotLight3D`; see [Scene graph & nodes](../engine/scene-graph-and-nodes.md#servers-and-render-nodes))
that wrap these light objects and register them with their world's `LightEnvironment`
(`SceneViewport.World3D.Lights`); `WorldEnvironment.AmbientColor` sets the ambient term, `AmbientEnergy` scales it and
`AmbientSource` (`Color` by default, or `Sky`) picks where it comes from.

## Key types

| Type | File | Fields (defaults) |
|---|---|---|
| `Light` (abstract) | [Light.cs](../../MainframeEngine/Src/Lighting/Light.cs) | `Position`, `Color = (1,1,1)` (sRGB; `LinearColor` is converted when set), `Intensity = 1`; shadows: `CastsShadows` (true for directional lights, false for point and spot lights, #304), `ShadowResolution` (per type), `ShadowBias = 0.5`, `ShadowNormalBias = 1.5` (texels), `ShadowOpacity = 1` (Godot's `shadow_opacity`, ADR 0123) |
| `DirectionalLight` | [DirectionalLight.cs](../../MainframeEngine/Src/Lighting/DirectionalLight.cs) | `Direction = normalize(-0.5,-1,-0.3)`. `Position` is used only by the gizmo. `ShadowResolution = 2048` (per cascade), `CascadeCount = 4`, `CascadeSplitLambda = 0.75`, `MaxShadowDistance = 100`, `CascadeBlend = 0.1` |
| `PointLight` | [PointLight.cs](../../MainframeEngine/Src/Lighting/PointLight.cs) | `Range = 10`, `ShadowResolution = 512` (cube face) |
| `SpotLight` | [SpotLight.cs](../../MainframeEngine/Src/Lighting/SpotLight.cs) | `Direction = -Y`, `Range = 20`, `InnerConeAngle = 15°`, `OuterConeAngle = 30°` (half-angles), `ShadowResolution = 1024` (atlas tile) |
| `LightEnvironment` | [LightEnvironment.cs](../../MainframeEngine/Src/Lighting/LightEnvironment.cs) | `AmbientColor = DefaultAmbientColor = (0.22,0.22,0.25)` (sRGB; ≈ 0.04 linear) |

### `LightEnvironment`

| Limit | Value |
|---|---|
| `MaxDirectional` | 4 |
| `MaxPoint` | 16 |
| `MaxSpot` | 8 |
| `ShaderLimits.MaxClusteredLights` | 2048 (unshadowed lights in view, [clustered](#clustered-lights)) |

- `AddLight(Light)` routes the light by its runtime type. Unknown subclasses are ignored.
  `RemoveLight(Light)` removes it (light nodes do both on enter/exit); `Count` counts every light.
- Lists (`DirectionalLights`, `PointLights`, `SpotLights`) are `internal`.
- **Shadowed lights in the UBO, unshadowed ones clustered**
  ([ADR 0306](../../memory/decisions/0306-clustered-lights.md)): the UBO and the shadow planner take only lit lights
  with `CastsShadows`. Lit point and spot lights with `CastsShadows = false` are shaded through the
  [light clusters](#clustered-lights), as many as are in view, and never take a UBO slot. The selection below ranks the
  casters only; the UBO prefix is kept right even without a selection (`ShadedPointCount` moves the lights the UBO cannot
  hold after the ones it can, each in its order).
- **Nearest-light selection** ([ADR 0217](../../memory/decisions/0217-nearest-light-selection.md)): when a world has
  more point or spot lights than `MaxPoint`/`MaxSpot`, `SelectLights(cameraPosition)` reorders that list in place so
  the lights nearest the camera come first; the UBO and the shadow planner take the first `MaxPoint`/`MaxSpot`, so they
  always agree. A light scores `max(0, distance(camera, light) − Range)` (a camera inside its range scores 0); ties go
  to the light added first. Last frame's selection keeps its slots unless a challenger's score is lower by 10 % plus
  0.25 units (`SelectionMarginFraction`, `SelectionMarginDistance`), so lamps at the cutoff do not flicker. The
  selected lights stay in the order they were added (their UBO slots, and which ones get the four point-shadow cubes
  and the spot atlas tiles, do not change as the camera moves); the dropped ones follow. A list within its limit is
  left in the order added, and directional lights are never reordered (over `MaxDirectional`, the first four added
  are kept). Insertion sorts, allocation-free.
- Lights at zero `Intensity` are not shaded: `SelectLights` moves them after the lit ones (within the limit too), and
  the UBO and the shadow planner take only the leading lit lights (`ShadedPointCount`, `ShadedSpotCount`), so a
  switched-off lamp costs no shader loop and no shadow map. Without a selection (no camera) a lit light after a dark
  one is skipped until the next one.
- `RenderServer.PrepareFrame` selects once per world per frame, before the shadow plan and any UBO write, with the
  camera of the view that renders that world: the root world with the main camera, a `SubViewport`'s own world with
  its camera (every viewport owns its world, so this is per view). A world with no camera that frame keeps its last
  order. Tree-less code calls `SelectLights` itself, or keeps the first lights added.
- Light gizmos are `LightGizmos.Draw(ScreenGizmoBatch, camera, viewport, lights, scale)`
  (`Rendering/Gizmos/`), queued by `RenderServer.RenderMain` for the root viewport while
  `RenderServer.ShowLightGizmos` is on: point lights as a dot with range rings, spot lights as cones, and
  directional lights as an arrow (projected along the light direction) plus sun icon. Points behind the camera are
  skipped.

`LightEnvironment` owns **no GPU resources**. The lights UBO is written through the shared
`internal LightEnvironment.WriteUbo(Span<byte>, in Vector3 cameraPosition)` (size `LightEnvironment.UboSize`):
once per frame (and view) into the shared set 0 by `FrameContext`, read by every lit pipeline (meshes, Spine).
Unit tests pin the layout.

## Lights UBO

std140, **1200 bytes** = `48 + 4×32 + 16×32 + 8×64`. Colours are written **linear** (`Light.LinearColor`,
ambient converted when set). Spine and future scene pipelines read it from the per-frame shared set 0,
binding 1 (`FrameContext`, written once per frame); shapes still bind their own copy as set 1, binding 0.
Shaders get the struct from `include/lights_data.slang` (no shadow set needed: the fog and the sky shaders read it) and
the shading loops from `include/lights.slang`. The render server sets `LightEnvironment.AmbientEnergy` and
`EnvironmentFlags` from the world's `WorldEnvironment` before each view writes the block.

![Lights UBO layout](../images/lights-ubo-layout.svg)

| Offset | Field | Packing |
|---|---|---|
| 0 | `vec4 ambientColor` | rgb = ambient colour × `AmbientEnergy`, w = `AmbientEnergy` (scales the sky's irradiance) |
| 16 | `vec4 cameraPosition` | xyz, w = environment flags as a float (`kEnv*` in `lights_data.slang`: 1 sky diffuse, 2 sky reflections, 4 no reflections) |
| 32 | `ivec4 counts` | x = dir, y = point, z = spot |
| 48 | `DirLight dir[4]` | `{dir.xyz, intensity}`, `{color.xyz, shadowOpacity}` |
| 176 | `PointLight point[16]` | `{pos.xyz, range}`, `{color.xyz, intensity}` |
| 688 | `SpotLight spot[8]` | `{pos.xyz, range}`, `{dir.xyz, intensity}`, `{color.xyz, cos(inner)}`, `{cos(outer), shadowOpacity, pad×2}` |

## Clustered lights

[ADR 0306](../../memory/decisions/0306-clustered-lights.md), issue #301. Unshadowed point and spot lights are binned per
view into a froxel grid, so a pixel shades only the lights whose volume reaches its cluster: hundreds to thousands of small
lights (street lamps, headlights, signs) cost what the ones on screen cost, not the total. Shadowed lights keep the UBO.

| Part | Where |
|---|---|
| Binning (CPU) | `LightClusters` ([LightClusters.cs](../../MainframeEngine/Src/Lighting/LightClusters.cs)), one per `FrameContext` |
| Buffer | set 0 binding 11 (`FrameContext.ClusteredLightsBinding`), a storage buffer per frame slot and view, made the first time the view has clustered lights; else a 128-byte header with no lights |
| Shaders | `include/light_clusters.slang` (`clusterAt`, `clusteredLight`); the loops `clusteredLightsBlinnPhong` and `clusteredLightsPbr` in `include/lights.slang`, called by both shading models and the water's light loop |
| Limits | `limits.json`: `MAX_CLUSTERED_LIGHTS` 2048, `CLUSTER_GRID_X/Y/Z` 16 × 9 × 24, `MAX_CLUSTER_ITEMS` 65536 |

How it works:

- **Grid.** 16 × 9 × 24 clusters (Doom 2016's 16 × 8 × 24, one more row for 16:9). x and y split the view's NDC evenly
  (about 120 px tiles at 1080p); z splits view depth logarithmically between the near plane and the far plane (capped at
  `LightClusters.MaxSliceDepth`, 10 km: the last slice then reaches to the far plane).
- **Bounds.** A point light's sphere is its range; a spot light's is the smallest sphere around its cone (Wronski, "Cull
  that cone"). For each depth slice the sphere reaches, the widest cross-section inside the slice gives a view-space box
  whose 8 corners, projected with the view's jittered projection, give the tiles (Persson's per-slice bounds). The box is
  conservative, so a fragment a light reaches always finds it in its cluster (`LightClusterTests` checks this against the
  shader's lookup). The same code works for orthographic cameras.
- **Workers.** Each light's tiles per depth slice are worked out on the [job](../engine/jobs.md) workers, 64 lights at a time
  (#363); the lists are then built on the main thread in light order, so they do not depend on the worker count.
- **Lists.** A counting sort: pass 1 gives each visible light its index and data and counts the lights per cluster, a
  prefix sum gives the offsets, pass 2 writes 16-bit indices. Each cluster record is `offset | count << 20`.
  Allocation-free (`ABuildAllocatesNothing`, the render test's allocation gate).
- **Lookup.** The shaders find a fragment's cluster from its world position with the header's view-projection and depth
  row, so no shading function takes a screen position. A view without clustered lights reads a count of 0 and skips the
  loop: its frames are the ones before.
- **Shading.** The UBO loops' terms: `attenuate`, `spotCone`, Blinn-Phong `calcPoint`/`calcSpot` or PBR `pbrLight`, no
  shadow, × the direct-light AO (`ssaoDirect`). The water's specular glints include them.
- **When.** `FrameContext.WriteCamera` keeps the view's matrices; `WriteLights` (from `Begin`) bins with them, so every
  view (sub-viewports, sky captures) has its own lists. Binning costs about 8 projections per light per depth slice it
  covers. 2,000 lights take about 0.12 ms on an M5 and 0.3 ms on a
  4-core cloud machine, where it was 0.7 ms before the workers (`LightClusterBenchmarks`).

Buffer layout (bytes): 0 the view-projection (16 floats, row-major), 64 the depth row (view depth = dot(world, 1)), 80
(log2 slice scale, bias, 0, 0), 96 the light count (uint); 128 the lights, 64 bytes each in the `SpotLight` layout
(`outerPad.y` = 1 for a spot light); 131 200 the cluster records (uint each, cluster (x, y, z) at (z · 9 + y) · 16 + x);
145 024 the index list (two 16-bit indices per uint). 276 096 bytes per slot and view.

### How other engines do it

- **Doom 2016** (idTech 6, SIGGRAPH 2016): clustered forward over 16 × 8 × 24 froxels with log depth slices, one list per
  cluster of lights, decals and probes.
- **Avalanche / Just Cause 3** (Persson, "Practical Clustered Shading", SIGGRAPH 2013): the same grid built on the CPU,
  per-slice sphere bounds, offset + count per cluster into one index list. The build here follows it.
- **Unreal** (`LightGridInjection.usf`): a compute pass culls local lights into 64-pixel cells × 32 log depth slices, at
  most 32 lights per cell (`r.Forward.LightGridPixelSize`, `r.Forward.LightGridSizeZ`, `r.Forward.MaxCulledLightsPerCell`);
  directional lights stay outside the grid.
- **Godot 4 Forward+** (`ClusterBuilderRD`): rasterizes light proxy shapes on the GPU into per-tile bitmasks with depth
  ranges, 512 clustered elements by default; shadowed lights share it.

### Changes from the proposal

- The proposal (`docs/design/future/clustered-lights.md`) shipped as written. Added on the way: `ShadedPointCount` /
  `ShadedSpotCount` partition the list (casters first) when no selection ran, so tree-less code that adds an unshadowed
  light before a caster keeps the caster in the UBO; `WriteCamera` clears the view's light count until `WriteLights` bins
  for that camera, so a view whose lights are not written this frame never reads another camera's lists.

## Shading model

`lights.slang` (`shadeLightsBlinnPhong(base, N, Ngeo, worldPos, specular, shininess)`; `Ngeo` is the geometric normal the shadow lookups offset along), used by `Mesh.vk.frag` with the material's specular strength and
shininess and by `SpineLit.vk.frag` through `shadeLights` (strength 0.3, exponent 32):

```
result = ambient · base
       + Σ_lights  color · intensity · (diffuse + 0.3 · pow(max(N·H, 0), 32)) · base · atten · spot · shadow
```

`ambient` is `iblDiffuse(N)` (`include/environment.slang`): the ambient colour, or the sky's irradiance when the world's
`AmbientSource` is `Sky` and the sky has been captured. With screen-space ambient occlusion (below) `Mesh.vk.frag` uses
the overload with the AO: `ambient · base · ssao`, and every light × `ssaoDirect(ssao)`.

| Term | Formula |
|---|---|
| Attenuation (point/spot) | `clamp(1 − d / range, 0, 1)²` |
| Spot cone | `clamp((cosθ − cosOuter) / max(cosInner − cosOuter, 1e-4), 0, 1)` |
| Shadow | the light's shadow code picks its map; see [Shadow system](shadow-system.md#sampling-and-filtering) |

A directional light's `shadow` also takes the clouds' shadow (ADR 0297): `cloudShadow(worldPos, L)` from
`include/clouds.slang`, its own factor after the `ShadowOpacity` lerp, with or without shadow maps, for the sun and the
moon. The same factor is in `foliage_lighting.slang`, `water.slang` (and the water's caustics and spray) and the
volumetric fog's march. It returns 1 while the world has no clouds. See [Clouds](clouds.md#cloud-shadows).

### PBR

`shadeLightsPbr(PbrSurface s, float3 Ngeo, float3 worldPos)` (`lights.slang`), with `PbrSurface { albedo, metallic,
roughness, ao, N }`. Every lit 3D shader of the later G8 lanes (foliage, terrain, water) calls it.

| Term | Formula |
|---|---|
| Roughness | perceptual `r` clamped to ≥ 0.045; α = r², a2 = α² |
| D (GGX) | `a2 / (π · ((N·H)² (a2 − 1) + 1)²)` |
| Visibility (Smith height-correlated) | `0.5 / (N·L √((N·V)² (1 − a2) + a2) + N·V √((N·L)² (1 − a2) + a2))` |
| F (Schlick) | `F0 + (1 − F0)(1 − V·H)⁵`, `F0 = lerp(0.04, albedo, metallic)` |
| Direct light | `(albedo (1 − metallic)(1 − F) + π · D · Vis · F) · radiance · N·L` |
| Ambient | `(iblDiffuse(N) · albedo (1 − metallic) + iblSpecular(R, r) · (F0 · A + B) · so) · ao`, (A, B) = `iblBrdf(N·V, r)`; without SSAO `ao` = `s.ao`, `so` = 1 |

With opaque screen-space reflections on (`PostProcessProfile.SsrEnabled`, ADR 0299), shaders that define
`MF_SCREEN_REFLECTIONS` (`StandardMaterial3D`, spatial shaders) replace the reflection term (`iblSpecular`, or the probes'
occluded reflection) with `lerp(reflection, ssr.rgb, ssr.a)` before the BRDF: the scene where a ray found it (traced at half
resolution, upsampled with depth-aware weights), below the roughness cut-off ([Screen-space reflections](screen-space-reflections.md#opaque-pbr)).

Light units are the Blinn-Phong ones: Lambert's 1/π is folded into the light (a light of energy 1 lights a white diffuse
surface at normal incidence to 1), so the specular lobe carries the π. `radiance` is colour × intensity × attenuation ×
spot cone × shadow, with the same shadow lookups, shadow opacity and cascade tint as Blinn-Phong.

### Screen-space ambient occlusion

`PostProcessProfile.SsaoEnabled` (on `WorldEnvironment.PostProcess`; [ADR 0165](../../memory/decisions/0165-ssao-gtao.md); GTAO, see
[Post-processing → SSAO](post-processing.md#ssao)) puts a per-pixel AO image at set 0 binding 5; without it the binding
is a white 1×1 image. The lit shaders read it at their fragment (`ambientOcclusionAt(SV_Position)`,
`include/ambient_occlusion.slang`) and pass it to the overloads that take `ssao`:
`shadeLightsBlinnPhong(…, ssao)`, `shadeLightsPbr(s, Ngeo, worldPos, ssao)`.

| Term | Formula | Setting (Godot name) |
|---|---|---|
| Ambient (`ao` above) | `ssaoCombine(m, ssao)` = `lerp(min(m, ssao), m · ssao, t)`, `m` the material's AO (ORM red, foliage vertex AO) | `SsaoAoChannelAffect` = t (0: the darker of the two) |
| Reflections (`so` above) | `min(1, Lagarde(N·V, ssao, α) / ssao)`, Lagarde and de Rousiers 2014: smooth surfaces seen face-on lose more | — |
| Direct light | × `ssaoDirect(ssao)` = `1 + (ssao − 1) · k` on every light's shadow term | `SsaoLightAffect` = k (default 0) |

`FrameData.AmbientOcclusion` carries k and t for the main view (0 otherwise). Without SSAO the image is 1 and k, t are 0,
so every factor is exactly 1 (or `m`) and the shaders produce the frames they produced before (bit-identical goldens).
Which shaders use it: `Mesh.vk.frag` (opaque and cutout; blended surfaces are not in the depth prepass, so the AO under
them is the background's and they skip it), `Foliage.vk.frag` (also its translucency, × `ssaoDirect`),
`TerrainSplat.vk.frag`, and `Water.vk.frag` for the light scattered in the water body only (the AO under water is the
bed's). Spine and the overloads without `ssao` are unchanged.

### Light probes

`LightProbeVolume` ([ADR 0170](../../memory/decisions/0170-light-probe-volume.md), G8e.1; Unreal's volumetric lightmap
plus sky light occlusion) is baked global illumination for a region: a grid of probes, each storing how much of the sky
it sees in every direction and the light bounced to it. Every lit surface in the world samples it, so the shade under a
canopy loses most of the sky and takes the colour of what surrounds it, and reflections there are occluded too. Code in
[`Src/Lighting/Probes/`](../../MainframeEngine/Src/Lighting/Probes/).

| Type | What |
|---|---|
| `LightProbeVolume` (node, `[Tool]`) | `Size` (32 × 16 × 32 m, centred on the node, axis-aligned), `Layout` (`Box`, `TerrainFollowing`), `ProbeSpacing` (2 m; Y unused when terrain-following), `LayerHeights` (terrain-following: up to eight heights above the ground, 0.3–27 m), `GroundHeight` (code only: `(x, z) → y`, wins over a terrain), `Terrain` (empty: the first `Terrain3D`), `RaysPerProbe` (256), `Bounces` (3), `Energy` (1, scales the bounce), `SkyOcclusion` (1; 0 = the sky everywhere, as without a volume), `OcclusionTint` (white), `Data`, `BakeWhenStale` (false), `Relight` (false), `RelightRays` (32, 8–64), `RelightProbesPerFrame` (1024), `DayNightCycle` (empty: the first one), `RebakeProbesPerFrame` (64). `Bake()`, `BakeInBackground()`, `CancelBake()`, `IsBakeCurrent()`, `CurrentBakeHash()`, `Invalidate(Aabb)`, `IsRebaking`, `RebakeRegion(Aabb, ProbeGrid)`, the `Baked` and `Rebaked` signals |
| `LightProbeData` (resource) | the bake: the grid (`ProbeGrid`), `BakeHash`, `RaysPerProbe`, `Bounces`, and a `.mfprobes` binary next to the `.mfres` (`DataFile`; float32 ground heights, float16 coefficients, LFS). `Save(path)`, `Sample(position, coefficients)` (the shaders' trilinear lookup on the CPU), `ToTexture()` |
| `ProbeBakeSettings`, `ProbeBakeResult` | rays, bounces, bounce rays, seed, the back-face fraction that marks a probe invalid (25 %), blur, threads; the result's data, time, probe, invalid-probe and ray counts |
| `GeometryInstance3D.GIMode` | Godot's `gi_mode`: `Static` (default) instances occlude and bounce in the bake; `Disabled` and `Dynamic` do not. Every lit surface samples the probes whatever its mode |
| `SphericalHarmonics`, `ShL2Rgb` | SH L1 projection and cosine convolution; the sky as SH L2 RGB for the bake |

**What a probe stores.** Sixteen numbers: the sky visibility as SH L1 (the fraction of the sky seen in each direction,
through the canopy's transmittance; kept apart from the sky's colour, so a new sky needs no re-bake), and the bounce
radiance as SH L1 RGB (sun and sky off terrain, bark, leaves, meshes and water, multi-bounce). On the GPU the volume is
one `RGBA16F` `Texture3D` of `CountX × (5 · CountY) × CountZ` texels: five slabs stacked along Y (sky, red, green, blue,
and the ground height under each column), sampled with the slabs' texel centres clamped so the hardware filter never
blends two slabs.

**The bake** (`ProbeBaker`, CPU, every core, deterministic for a seed whatever the thread count): the scene becomes
ray-traceable proxies (`ProbeBakeSceneBuilder`): the terrain's height field with a min–max pyramid, trees and
`TreeScatter`s as branch capsules plus a 0.5 m leaf-density grid (Beer–Lambert, leaves passing their
`FoliageMaterial3D.Translucency` of the light behind them, as the foliage shader does), `Static` meshes' triangles in a
BVH, water as its surface (albedo 0.05). Albedos are the materials' colours × their textures' alpha-weighted mean. Per
probe, `RaysPerProbe` Fibonacci directions with a per-probe rotation:

1. **Visibility:** each ray's transmittance to the sky, projected onto SH L1. A probe whose rays hit back faces more
   than 25 % of the time is inside geometry and takes its valid neighbours' mean (dilation), so trilinear filtering
   needs no weights.
2. **Bounce** passes: each ray's first solid hit, or a leaf that scatters it; its radiance is albedo × (sun × N·L × the
   sun's transmittance + sky × the nearest probe's visibility + the nearest probe's bounce of the previous pass).
3. **Blur:** [1 2 1] along each axis.

`BakeHash` hashes everything the bake reads (proxies, materials, sun, sky, grid and settings); `CurrentBakeHash()`
fingerprints the same inputs without building proxies (≈ 40 ms for the Forest). A missing bake renders as if there
were no volume; a stale one keeps rendering until a new bake replaces it. With `BakeWhenStale` the volume bakes in the background once its siblings are ready and logs a
warning. A background bake reads the scene on the main thread only as far as `ProbeBakeSceneBuilder.Capture` goes
(transforms, placements, variants, the terrain's cells, copied: ≈ 0.2 s for the Forest in a Debug build) and builds the
proxies on its task ([ADR 0238](../../memory/decisions/0238-editor-async-loading.md); before, ≈ 4.7 s on the main
thread). **Baking:** the editor's Bake Lighting button on the volume's inspector (background, cancellable; saves
`<scene>-lighting.mfres` next to the scene, or over the existing data, as one undoable change of `Data`), `Bake()` in
code, or `--bake-lighting` on a game (`GameSession.BakeLighting`: bakes every volume of the start scene, nodes and
[entities](lights-of-entities.md#baking-probes), saves under
`--project`'s folder, quits; works with `--headless`).

**Shading** (`include/probes.slang`, `include/indirect.slang`). Set 0 binding 6 holds the volume
(`FrameContext.ProbeVolumeBinding`), `FrameData.probe*` the grid (origin, 1/spacing, layout, counts, energy, layer
table, occlusion strength and tint). With a volume bound (`probesActive()`), `shadeLightsPbr` and `shadeLightsBlinnPhong`
replace the sky ambient term:

| Term | With probes |
|---|---|
| Where | `worldPos + Ngeo · 0.3 · spacing + V · 0.1`: off the surface and towards the eye, so a probe behind a wall or under the ground is never the nearest |
| Sky visibility | the SH L1 sky convolved with the cosine lobe at N, 0..1 |
| Sky light | `probeSkyLight(v)` = v + (1 − v) · (1 − `SkyOcclusion`) · `OcclusionTint`: the visible sky, plus the share of the blocked sky the strength leaves, tinted (under a canopy, light its leaves scatter in place of the sky) |
| Bent normal | N leaned towards GTAO's bent normal where SSAO ran (small scale), then towards the probe's open-sky direction × 0.5 (large scale) |
| Diffuse | `(iblDiffuse(bent) · skyLight + bounce(N) · Energy) · multiBounceAo(ao, albedo)`, Jimenez et al. 2016's multi-bounce fit on the material/SSAO AO, so bright leaves and moss do not go grey |
| Specular | the sky reflection × the specular occlusion (the visibility along R, widened towards the diffuse one with roughness, with `SkyOcclusion` applied) + the bounce seen along R where the sky is blocked |
| Foliage | the leaf's back side passes `Translucency` × the probes' light around −N (a canopy out of the sun still glows from below); the vertex canopy AO (`Custom0.w`) keeps 40 % of its strength (`kCanopyAoWithProbes`), the probes carry the canopy's occlusion |
| Volumetric fog | the march's sky ambient × `probeOpenSky(p)` (the mean visibility, strength and tint), looked up every fourth step |

Without a volume the binding is a 1×1×1 zero texture, `probeOrigin.w` is 0, and every path is the one before ADR 0170
(bit-identical goldens). Only the world's first visible volume with data is bound (a second logs a warning); the render
server uploads it when it first draws the world and again when its data changes (`Texture3DGpu`), and binds it per view
like the sky maps, so sub-viewports and editor tabs show their own world's probes. Per-frame cost: no allocation; four
(box) or five (terrain-following) fetches per lit pixel.

**The Forest** commits its bake (`Assets/Scenes/forest-lighting.mfres` + `.mfprobes`, 4.3 MB in LFS): terrain-following
over the 256 m valley at 2 m, eight layers to 27 m (129 × 8 × 129 = 133 128 probes, a 5.3 MB texture), 192 rays, two
bounces, `Energy` 2.4, `SkyOcclusion` 0.5, a pale green `OcclusionTint`, and `BakeWhenStale` (the valley is generated at
load, so a generator change re-bakes in the background, about a minute, until the bake is committed again with
`--bake-lighting --project Examples/Forest`). See [Forest → Light probes](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md#light-probes).

#### Terrain-following over any heightfield

`ProbeLayout.TerrainFollowing` stands each column on the ground under it. The ground comes from, in this order,
`GroundHeight` (a `Func<float, float, float>`, world X and Z to world Y; code only, a delegate cannot be serialised),
`Terrain` (or the first `Terrain3D`), else the volume's own height with one warning. The function is sampled on the
main thread, once per column, when a bake starts and when `CurrentBakeHash()` runs, so game code never runs on a bake
worker; the heights go into the bake hash, so a new seed's island makes the bake stale. A `Box` volume never calls it.
The shaders need nothing: slab 4 carries the ground height per column, whatever its source.

```csharp
var volume = new LightProbeVolume
{
    Layout = ProbeLayout.TerrainFollowing,
    Size = new Vector3(2880f, 0f, 2880f),
    ProbeSpacing = new Vector3(16f, 0f, 16f),   // 16 m outdoors: the relight data scales with the probe count
    LayerHeights = [0.5f, 2f, 5f, 10f, 20f, 40f],
    GroundHeight = island.HeightAt,              // a generated island mesh: no Terrain3D needed
    BakeWhenStale = true,                        // bakes per seed at load
    Relight = true,                              // the bounce follows the scene's DayNightCycle
};
```

#### Relighting with the day/night cycle

[ADR 0300](../../memory/decisions/0300-probe-relighting.md) (#261). With `Relight` on and a `DayNightCycle` in the
scene (`DayNightCycle`, or the first one under the root), the bounce slabs follow the sun through the day with no
re-bake; the sky visibility (slab 0) is geometry only and stays as baked. A volume with `Relight` and no cycle warns once
and stays static.

**What a relightable bake keeps** (`ProbeRelightData`, internal, in memory only: not in `.mfprobes`):

- **Hits.** After the bounce passes, each valid probe traces `RelightRays` more Fibonacci directions (its own rotation,
  so the directions come back from `(Seed, probe)` and are not stored); a `ulong` mask of which rays hit and a start
  index into a flat array, 8 bytes per hit: distance (half), octahedral normal (8 + 8 bits), sRGB albedo (24 bits), and
  a kind byte (leaf, and the leaf's transmission in 4 bits).
- **The sun's visibility along the cycle's path.** `ProbeSunPath` (latitude, day of year, north) gives 16 key hours
  spread evenly from sunrise to sunset; at every hit the bake traces the sun's transmittance at each key (0 behind a
  solid, e^−τ through a canopy), 4 bits each: 8 bytes per hit. Keys where the surface faces away from the sun are not
  traced.
- **Dilation:** for each invalid probe, the 6-bit mask of the neighbours `Dilate` averaged. And the raw (unblurred)
  coefficients, the relight's starting point.
- **The hash** leaves the sun direction, its radiance and the sky out (`ProbeBakeSceneBuilder.Fingerprint(excludeLighting: true)`)
  and adds the path and `RelightRays`: the bake stays current all day, and a new `Latitude`, `DayOfYear` or
  `NorthDegrees` makes it stale (with `BakeWhenStale`, a background re-bake).

**The relight** (`ProbeRelighter`, owned by the volume while `Relight` is on and its data has relight data):

- **A step.** When the cycle's `SunSteps` changes, the volume snapshots the step's hour (`DayNightCycle.StepTimeOfDay`),
  the sun's direction and the `Sun` light's `LinearColor × Intensity`, and a one-chunk job rebuilds the sky's SH
  (`ProbeBakeSceneBuilder.SkyInto`, allocation-free; it is taken on the next frame). A step during a sweep is used
  from the next slice on; nothing queues.
- **The sweep.** z slices, `ceil(RelightProbesPerFrame / (CountX · CountY))` of them per frame as one job on the shared
  workers ([Jobs](../engine/jobs.md), one chunk per (z, y) row, profiler marker `Probes: relight`), completed in the next
  frame's `OnProcess`. A probe's relight is the bake's bounce integral over its hits: albedo × (sun × N·L × the key
  visibility blended at the hour + the sky × the hit's nearest probe's visibility + that probe's bounce of the
  previous sweep), leaves lit from behind by their transmission, projected on SH L1. Invalid probes take the mean of
  their recorded neighbours. Two raw buffers (read the last sweep, write the next), so the result is bit-for-bit the
  same with 0, 1 or 7 workers.
- **Publishing.** Slice z is published once z + 1 is done, with the bake's [1 2 1] blur: into `LightProbeData`'s CPU
  coefficients (so `Sample` and the probe overlay see it) and the texture's CPU texels, then the render server uploads
  the bounce slabs of the dirty slices (`Texture3DGpu.UploadRegion` → `UploadQueue.UploadImageRegion`, ShaderReadOnly →
  TransferDst → ShaderReadOnly; no new image, no descriptor rewrite).
- **Idle.** Each sweep reads the last, so the relight converges to every bounce, where the bake stops at `Bounces`.
  It goes idle (no jobs) once `Bounces` sweeps have run since the last step and the last sweep changed the bounce by
  at most 0.5 %. A still clock costs nothing.
- **Night:** the CPU sky has no moon or night glow, so after sunset the bounce falls to what the sky model gives (close
  to zero) and night shade is sky ambient and AO.

**Costs** (M5, Release): measured at the Forest's scale by `ProbeRelightForestMeasurement` (explicit; a rolling 320 m terrain with
≈ 2 400 trees and 180 bushes under the Forest's volume: 129 × 8 × 129 = 133 128 probes, 192 rays, 2 bounces,
`RelightRays` 32), on 10 cores while other builds ran, so the times spread between two runs:

| | Forest scale |
|---|---|
| Bake | 15.5–28.3 s static, 39.8–50.3 s relightable (≈ 1.8–2.6 ×) |
| Relight data | 69.7 MB (549 B per probe, 28.7 hits per probe: under trees almost every ray hits) + 16.3 MB working set |
| Worker time per frame (one 1 032-probe slice, one thread) | 3.3–4.9 ms (3.2–4.8 µs per probe) |
| The slice job's wall time on 9 workers | 1.1–1.8 ms mean (it overlaps the frame: completed in the next one) |
| Main thread per frame (publish, blur, sky hand-over) | 0.04–0.08 ms; the very first frame of a relighter 17 ms once (not investigated) |
| One sweep | 129 frames, 2.1 s at 60 fps; under 2° of sun at a 10-minute day |
| GPU upload | one 1 032 × 3-slab region per frame, 24.8 KB |

`ProbeRelightBenchmarks.RelightSlice` (one slice of a canned floor-and-walls bake, 0.70 ms, 0 B) is in `baseline.json`.
At Walkaway's 16 m spacing a 2 880 m island with six layers is 181 × 6 × 181 = 196 566 probes: ≈ 133 MB at the
Forest's hit rate, less in the open. Use 16 m outdoors.

**Accuracy:** relit from a noon bake to 17:00, the analytic test scene's bounce matches a fresh bake at 17:00 (8
bounces, converged as the relight is) within 2.3 % mean and 9 % RMS facing up and within 1.2 % / 3.3 % towards the
walls (`ProbeRelightTests.RelightAtFivePmMatchesAFreshBakeAtFivePm`). The `probes` render test's `probes-relight` run
relights its scene from noon to 17:00 and checks the red wall's bleed doubles (red share 0.09 → 0.18), with the
validation and allocation gates (0 B per frame over 240 frames of a stepping sun).

##### Changes from the proposal

- **Its own ray set.** The proposal reused `RelightRays` of the last bounce pass's rays; the bake traces a separate
  record pass (pass 1000) of `RelightRays` Fibonacci directions instead, so every recorded ray is a full sample of the
  sphere and none of the bounce passes changes.
- **Idle needs convergence.** "`Bounces` quiet sweeps" left a noon residue at 17:00 (11.8 % off): the relight also waits
  for a sweep that changes the bounce's c0 terms by at most 0.5 %. The accuracy test compares against a converged
  (8-bounce) fresh bake, and per direction in luminance, as the scenario says (per channel, a dim green term amplified
  noise).
- **The working set** is two buffers of all 16 coefficients (128 B per probe; the visibility copied once), not 120 B
  of bounce and halves; the upload packs halves from the texture's CPU texels.
- **The sky's SH** is taken the frame after its job ends (never waited on), and one chunk per (z, y) row, not per z.
- `ProbeSunPath` is a public type (the path is part of a relightable bake's identity).

#### Re-baking changed geometry

[ADR 0310](../../memory/decisions/0310-incremental-probe-rebake.md) (#311). A builder adds and removes buildings all
the time; `LightProbeVolume.Invalidate(Aabb region)` re-bakes only the probes near a region that changed, in the
background and spread over frames:

```csharp
probes.Invalidate(building.WorldBounds); // placed, removed or moved: call for the old and the new bounds
```

- **Which probes.** Those inside the region grown by its height (a wall shades the sky down to 45°) plus one probe
  spacing (the blur and the trilinear filter) on every side: `LightProbeVolume.RebakeRegion`. A caller that wants more
  reach passes a bigger box.
- **When.** The volume's next process takes every region invalidated so far, marks their probes and captures the scene
  (main thread, cheap); the bake scene is built on a task (one long build would hold a shared worker); then
  `ProbeRebaker` traces the marked probes on the shared job workers, `RebakeProbesPerFrame` (64) a batch, one batch in
  flight: a batch not done by the next frame is left running, never waited for, so a slow one stretches over frames
  instead of stalling one. Regions invalidated meanwhile wait for the next capture. With a background bake running the
  re-bake waits for it; a volume without data ignores the call (its first bake sees the geometry). `Rebaked` fires when
  every region is done; `IsRebaking` says one is pending.
- **The capture** (#485) reads only what changed. The volume keeps a `ProbeBakeSceneBuilder.SceneCache` between
  re-bakes: every node's captured input, every proxy built from it, and the last scene. The main thread still walks the
  nodes (a visibility test and a few compares each: 0.2 ms for the 4 200 nodes of the measured island) but reads a node
  again only when its stamp moved, and the task rebuilds only what those nodes use:

  | Kept | Read or built again when |
  |------|--------------------------|
  | The terrain's heights, splat cells and water; its height-field proxy | `TerrainData.Version` moved (every edit bumps it); the proxy also when the terrain moved or its material's colours changed |
  | A `MeshInstance3D`'s input (mesh, override, world transform) | its transform, mesh, material override, `Mesh.Version` or a surface material's `Version` changed |
  | A `MultiMeshInstance3D`'s world transforms (one array, not a step per instance) | the same, or `MultiMesh.Version` or the drawn instance count changed |
  | A `TreeScatter`'s resolved placements | `SetPlacements` gave it other data, its transform or species list changed, or a species now resolves to other variants |
  | A `Tree3D`'s input | its transform, `TreeMesh` or a material changed |
  | A mesh's triangle BVH, a tree variant's capsules and canopy grid | the mesh's or the variant's content stamp moved (a moved or re-instanced mesh keeps its proxy) |
  | The branch BVH of every tree's capsules in world space | any tree instance was added, removed, moved or rebuilt |
  | The scene | anything above, the sun or the sky changed; an unchanged scene is returned as it is |

  Hidden, removed and no longer `Static` nodes drop out at the walk, and their inputs are forgotten at the end of the
  capture. The sun and the sky are read each time (two nodes). Texture colours (the mean of an albedo texture) are
  kept per texture object: pixels changed in place under the same `Texture2D` are not seen until the cache is dropped,
  the one change a re-bake does not follow (the bake's hash does not see it either: it hashes the path and the size).
  A new bake or leaving the tree drops the cache; `Bake`, `BakeInBackground` and the stale check
  never use it. The probes are those of a capture that reads everything, bit for bit
  (`ProbeRebakeCacheTests`, after each kind of change).

  Measured on an island like a game's (`ProbeRebakeCaptureMeasurement`, run by hand, Release, M-series: a 2 048 m
  terrain, a scatter of 30 000 trees, 200 `Tree3D`, 16 multimeshes of 2 500, 3 000 chunk meshes, 1 000 props; 74 200
  instances and 715 000 branch capsules), a re-bake after one chunk got a new mesh:

  | | Before | With the cache |
  |--|--------|----------------|
  | Main thread, the capture | 5–9 ms, 12.2 MB | 0.5 ms, 42 KB |
  | The build task | 0.6 s, 308 MB (0.4 s and 210 MB of it the branch BVH) | 40 ms, 43 MB (the instance list and the grids) |
  | Nothing changed | the same as above | 0.2 ms, 37 KB; no build |

  The cache holds about 95 MB more than the scene alone (the terrain copies are most of it). The first re-bake after a
  bake fills it and costs what a capture did before (20–30 ms on the main thread with the terrain copy). With
  `Relight`, each re-bake also swaps the relight data: 26 MB of new arrays for 50 000 probes at the end of the pass,
  not changed here.
- **The passes** are the bake's on the work set: sky visibility and validity (the same rays per probe as a full bake),
  the fix-up of probes now inside geometry from their six neighbours (every probe outside the set counts as filled),
  then `Bounces` bounce passes whose nearest-probe lookups read the volume's current probes, so the set converges with
  its surroundings. Each pass ends on the main thread: the work set is blurred like the bake (the product of the [1 2 1]
  axis weights over the 27 probes around) and written into `LightProbeData` and its texture's texels in place; the
  render server uploads the touched z slices whole, straight from the texels. Visibility shows within one pass.
- **Relightable volumes** (ADR 0300) re-record the work set's relight hits and sun keys instead of bouncing and swap in
  a new `ProbeRelightData` (new arrays: the relighter in flight keeps reading the old); the volume starts a new relighter
  from it, which re-integrates every bounce at the current hour. Only the visibility is published by the re-bake.
- **The hash stays.** `BakeHash` is not updated: a re-bake approximates a full bake, so the editor still calls the data
  stale.

**Accuracy:** the work set's interior (probes whose 27 neighbours were all re-baked) matches a full bake's visibility
within 10⁻³ and its bounce towards a new tower within 25 % (`ProbeRebakeTests`); every probe outside the set keeps its
value exactly. A static bake keeps no raw coefficients, so the re-bake starts from the published (blurred) ones and the
probes at the edge of a set blur their untouched neighbours twice; a relightable bake has its raw coefficients and does
not. The `probes` render test's `probes-rebake` run places a tower after the bake: the floor beside it darkens (0.160 →
0.131 linear) and its ratio to open floor matches the re-baked probes (0.854, predicted 0.860); `probes-rebake-alloc`
keeps a re-bake of four probes a batch running through 240 measured frames at 0 B.

#### Debugging the probes

G8e.1's inspection tools ([ADR 0275](../../memory/decisions/0275-indirect-light-view-and-probe-overlay.md)):

- **Indirect light only** (`RenderDebugView.IndirectLight`; `MAINFRAME_DEBUG_VIEW=indirect`; the editor's View ›
  Indirect Light Only, `SubViewport.DebugView`): the view's lights UBO is written without its lights
  (`LightEnvironment.WriteUbo(…, directLights: false)`: counts 0, slots zeroed, the ambient header kept), so every lit
  surface shows its albedo under the ambient term alone: the sky's light, the probes' sky visibility and bounce, the AO.
  Emission, fog and post-processing stay. A leak is a bright surface where the sky is hidden; a dark pocket a black one
  in the open. The `probes` render test's `probes-indirect` run checks that the sun adds nothing and the baked bounce stays.
- **Show Light Probes** (the editor's View menu, `view.probes`; `LightProbeOverlay`): the baked probes of every volume
  within 24 m of the camera (8 192 at most, nearest columns first) as small crosses in the view's depth-tested lines.
  Brightness = the sky visibility toward up (cosine-weighted: white = open sky, black = hidden), tint = the bounce light
  toward up × `Energy`. Read from the CPU coefficients, 0 B per frame. Invalid probes cannot be shown: the bake dilates
  them away and stores no validity.

![The Forest in the editor's Indirect Light Only view with Show Light Probes: a path under the canopy lit by the sky, the probes and AO alone, the probes as grey crosses (dim under the trees)](../images/editor-probes.png)

### Image-based lighting fallbacks

The ambient helpers (`include/environment.slang`) fall back without a captured sky: `iblDiffuse` returns the ambient
colour, `iblSpecular` a uniform environment of the ambient colour (or nothing when `ReflectedLightSource` is
`Disabled`). See [Sky → Image-based lighting](sky.md#image-based-lighting) and `BrdfLut` for the split-sum table.

### Fog

`include/fog.slang`: `applyFog(color, worldPos)` for surfaces and `applySkyFog(color, dir)` for the sky, from
`FrameData.fogColor` / `fogParams` (`WorldEnvironment.Fog*`). Both return the colour unchanged while fog is off
(`fogColor.a == 0`, the default).

- Density at height y is `FogDensity · exp(−FogHeightDensity · max(y − FogHeight, 0))`: uniform below the fog height,
  thinning above it. The optical depth along the camera ray is integrated exactly (the antiderivative of the density),
  so the fog is right with the camera inside or above it. `amount = 1 − exp(−depth)`.
- Sun scatter (Godot's `fog_sun_scatter`) adds `dir[0].color · intensity · max(V · toSun, 0)⁸ · FogSunScatter` to the fog
  colour.
- **Aerial perspective** (`FogAerialPerspective`, 0 by default, Godot's `fog_aerial_perspective`): the fog colour
  blends from `FogLightColor` (0) to the sky just above the horizon in the view direction (1), sampled from the sharp
  mip of the baked radiance cube at `max(V.y, 0.05)`, so far geometry fades into the sky's own colour at every hour (blue
  haze by day, orange towards a sunset, dark at night). It is active only with a sky, `ReflectedLightSource` not
  `Disabled` and the radiance baked (`kEnvSkySpecular`); otherwise it is silently off and the fog keeps
  `FogLightColor`. Shaders without the radiance cube keep the authored colour too: `Label3D` text (`Text3D.vk.frag`).
  The sky pass fogs toward the same horizon colour (the sky-view LUT at `max(dir.y, 0.05)`), so fogged geometry meets
  the horizon without a seam.
- **The sky** gets only height fog: the ray to infinite height through the thinning fog, so the horizon fades into the
  fog and the zenith keeps most of its colour. Uniform fog (height density 0) leaves the sky clear (it would otherwise
  turn the whole sky to fog). The sky lighting capture is unfogged.
- `Mesh.vk.frag` fogs opaque and blended surfaces after emission.

## Day/night cycle

`DayNightCycle` ([DayNightCycle.cs](../../MainframeEngine/Src/Scene/Nodes3D/DayNightCycle.cs),
[ADR 0292](../../memory/decisions/0292-day-night-cycle.md)) moves a sun and a moon from one `TimeOfDay` and drives the
light colour, the shadows, the ambient energy and the physical sky's night from them. Physics first: sunlight is warm at
sunset because the atmosphere says so, not because of a colour curve.

- **Lights.** The node owns two `DirectionalLight3D` children, `Sun` and `Moon`, created in its constructor in that
  order, so the sun is the world's first directional light (the physical sky's sun and the light shafts' light) all day
  and night, as long as no other directional light is registered first (the cycle logs a warning when one is). Neither is ever hidden: hiding unregisters a light and showing it appends it at the end, which would
  make the moon the sky's sun. Lights are placed by direction only; put the node anywhere.
- **Inputs:** `TimeOfDay` (hours, wrapped into [0, 24); solar time), `DayLengthSeconds` (real seconds per 24 h; 0, the
  default, pauses), `Latitude` (40), `DayOfYear` (172, the June solstice), `NorthDegrees` (rotates the path about +Y),
  `SunStepDegrees` (0.25), `SunIlluminance` (1.2, the sun's energy at full transmittance), `MoonEnergy` (0.25),
  `MoonColor` (0.55, 0.65, 1; sRGB), `NightAmbientFloor` (0.6). **Outputs** for game code: `SunElevation` (degrees),
  `Daylight` (`smoothstep(−8°, 4°, elevation)`: 0 at night, 1 by day) and `SunSteps`.
- **Directions.** `SolarPosition.SunDirection(hours, latitude, day, north)`: declination from the day, hour angle from
  the time; north is −Z, east +X. The moon is the sun's position 12 h later (a full moon every night). A fixed time
  gives the same frame every run.
- **Sun colour.** `PhysicalSkySettings.SunTransmittance` towards the sun, divided by its largest channel, is the light's
  colour; `SunIlluminance` × that channel is its energy (0 below the horizon). `SkyIlluminance` is set to white ×
  `SunIlluminance`, so the sky's input stays top-of-atmosphere sunlight and the sky attenuates it once
  ([Sky](sky.md#parameters)). Without a physical sky the transmittance is 1 above the horizon and 0 below.
- **Moon.** Energy `MoonEnergy` × `smoothstep(−2°, −8°, sun elevation)` × `smoothstep(0°, 5°, moon elevation)`: it fades
  in as the sun sets and over its own first 5° above the horizon (no pop at moonrise). Stylized: brighter and bluer than
  a real moon, so the night reads blue and dark rather than black.
- **Stepping and the shadow cache.** The lights, the sky and the ambient change only when the sun has moved at least
  `SunStepDegrees` since the last step (`Apply`), never in between. Between steps every light direction is bit-for-bit
  equal, so `ShadowCacheMode.Staggered` keeps its cascades and the far shadow ([Shadow system](shadow-system.md)), the
  sky-view LUT is not re-rendered and the lighting capture is not re-baked. At a 24-minute game day a 0.25° step comes
  about once a second; at a step every cascade re-renders in one frame. A day of a few seconds steps every frame (the
  honest worst case). Setting `Latitude`, `DayOfYear`, `NorthDegrees`, `SunIlluminance`, `MoonEnergy`, `MoonColor` or
  `NightAmbientFloor` to a different value forces a step on the next update; the same value does nothing.
- **Shadow swap.** Only the first shadowed directional light gets cascades. The cycle sets `CastsShadows` on one light
  at a time: the sun while it is above −4°, the moon below. At −4° both lights are faint, so the hand-over does not show.
- **Ambient.** With `AmbientSource = Sky` the ambient follows the sky's capture, night glow included. The cycle also
  scales `WorldEnvironment.AmbientEnergy` by `lerp(NightAmbientFloor, 1, Daylight)` (from the value it found when ready),
  so nights stay readable.
- **The physical sky's night** ([Sky → Night](sky.md#night)): each step sets `MoonDirection`, `MoonColor` (fading with
  the moon light), `StarsRotation` (15° an hour about the celestial pole) and `NightFactor = 1 − Daylight`.
- **Light probes.** A probe volume is baked for one sun direction and the cycle does not re-bake it: turn on the
  volume's `Relight` and its bounce follows the cycle ([Relighting with the day/night cycle](#relighting-with-the-daynight-cycle),
  ADR 0300). Without `Relight`, a bake made under a moving sun goes stale (it keeps rendering).
- Allocates nothing per frame (`day-night --count 3`, an allocation gate).

```csharp
scene.AddChild(new WorldEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical, NightSkyEnergy = 0.1f, StarsEnergy = 1f },
                                      AmbientSource = AmbientSource.Sky, FogEnabled = true, FogAerialPerspective = 1f });
scene.AddChild(new DayNightCycle { TimeOfDay = 10.5f, DayLengthSeconds = 24f * 60f }); // after the environment: it reads it when ready
```

`StarsEnergy = 1f` suits a game camera; the render test scene uses 8 at 640×480 so the stars show at that size.

## Shadows

A light casts shadows when `CastsShadows` is true: by default directional lights do and point and spot lights do not
(Godot's `shadow_enabled`; #304). A point light's shadow is a cube map, six passes a frame, so lamps opt in. Scenes
written before the change (`OmniLight3D`/`SpotLight3D` version 1) omitted the old default, and their migration writes
`CastsShadows: true` back when it is absent, so they keep their shadows. A game type deriving from `OmniLight3D` or
`SpotLight3D` has its own version and no such migration: its lights lose shadows unless it sets `CastsShadows`. Lights
built in code follow the new default; set `CastsShadows = true` on the ones that should cast.

The shadow system decides which map each shadowed light gets:

- the first shadowed directional light: cascades (a light that is hidden and shown again is appended to the end of its
  list, so re-showing a directional light can change which one gets the cascades);
- other directional and spot lights: atlas tiles;
- the first four shadowed point lights: cubes.

The lights UBO is unchanged; the shadow set's codes map each light index to its map. The light nodes export the
settings (`CastsShadows`, `ShadowResolution`, `ShadowBias`, `ShadowNormalBias`, `ShadowOpacity`; on `DirectionalLight3D` also
`ShadowCascades`, `ShadowSplitLambda`, `ShadowMaxDistance`, `ShadowCascadeBlend`). Scenes save them when they differ
from the defaults. `ShadowOpacity` (Godot's `shadow_opacity`, [ADR 0123](../../memory/decisions/0123-godot-shadow-opacity.md))
lightens the shadow: `lights.slang` uses `lerp(1, shadow, opacity)` for directional and spot lights. See
[Shadow system](shadow-system.md).

## Usage

```csharp
// Scene tree: a light node drives a DirectionalLight from its transform (direction = global -Z).
var sun = new DirectionalLight3D { Position = new(0, 5, 0), Energy = 0.9f };
sun.LookAt(sun.Position + Vector3.Normalize(new(0, -0.5f, -1)));
Root.AddChild(sun);   // registered in Root.World3D.Lights while visible; synced after process when it moves

// Tree-less: a LightEnvironment by hand.
var lights = new LightEnvironment();
lights.AddLight(new DirectionalLight { Direction = Vector3.Normalize(new(0, -0.5f, -1)), Intensity = 0.9f });
node.Draw(camera, lights);                                   // main pass
shadowSystem.RenderShadows(lights, draw2D, drawPoint);       // shadow pass (no camera fit, no culling)
```

## Invariants

- The light limits come from `Assets/Shaders/limits.json` (generated `ShaderLimits` / `include/limits.slang`).
- The clustered-light buffer layout in `LightClusters` must match `include/light_clusters.slang`'s offsets, and the
  shader's cluster lookup (`clusterAt`) must match `LightClusters`' tile and slice functions.
- The UBO layout must match the shader `LightsUBO` struct byte for byte.

## Known issues

- A `DirectionalLight3D` added to the world before a `DayNightCycle` becomes the physical sky's sun and takes the shadow
  cascades; the cycle only warns once when it is ready. Add the cycle first.
- Clustered lights (ADR 0306) cast no shadows, and the volumetric fog does not see them. Past 2048 visible ones, or
  65 536 cluster entries, the rest are dropped in list order (one warning), not the farthest first. Binning runs on the
  main thread (not the job system).
- Over the limits, the shadow-casting lights far from the camera are dropped (ADR 0217) with no warning, and a dropped lamp still
  disappears at once rather than fading out when it leaves the selection. Point-light shadow cubes go to the first
  four shadow-casting lights of the selection in the order added, not to the nearest four.
- Point lights ignore `ShadowOpacity` (their UBO entry has no free slot; ADR 0123).
- Directional gizmo arrows are not projected through the camera.
- PBR has no `MetallicSpecular`, per-material `AoLightAffect` or multi-scattering energy compensation yet; without a
  probe volume specular occlusion comes only from SSAO (not from the material's AO) and there is no bent normal.
- Light probes (ADR 0170) are static: one sun direction per bake; a sun far from the baked one makes the bake stale (it
  keeps rendering, or re-bakes with `BakeWhenStale`); moved geometry re-bakes only where the game calls `Invalidate`
  (ADR 0310: nothing detects it). `Relight` (ADR 0300) follows only a
  `DayNightCycle`'s path, not a freely moved sun; its data is not saved (a relightable volume bakes at load); a new
  latitude, day or north re-bakes; at night the bounce has no moon. The probe overlay draws crosses
  near the camera, not SH spheres, and cannot show invalid probes (ADR 0275); the volume is axis-aligned (rotation ignored); the sky irradiance stays a cube (the SH L2 move is
  not needed while set 0 has five images); dynamic objects sample the probes but do not occlude them.
- The analytic fog's aerial perspective is one colour per view direction (the sky at the horizon), not Hillaire's
  per-distance aerial-perspective volume; the volumetric fog (ADR 0171) takes the sun only, no local lights (froxels
  wait for compute).
- `DayNightCycle`: no textured or phased moon, no seasons in the moon's path (it is the sun's path 12 h later), and the
  ambient energy it scales is read once, when it is ready (change `AmbientEnergy` later and the cycle overwrites it).

## Related docs

[Shadow system](shadow-system.md) · [Shaders](../shaders/shaders.md) ·
[Materials & meshes](materials-and-meshes.md) · [Color pipeline](color-pipeline.md)
