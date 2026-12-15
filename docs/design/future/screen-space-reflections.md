# Proposal: Long-range and opaque screen-space reflections

**Status:** draft · **Milestone:** none yet (a game-pulled rendering feature, ADR 0290; issue
[#259](https://github.com/Mainframe-Games/mainframe-engine/issues/259), tracked in the game as
Mainframe-Games/solarpunk-colonysim#14) · **Depends on:** [Water](../water.md#screen-space-reflections) (ADR 0173:
the scene copy and today's march), [Post-processing](../post-processing.md) (ADR 0163: the depth prepass and the post
stages), PBR ([ADR 0255](../../../memory/decisions/0255-pbr-is-the-default-shading.md)), the sky's IBL and light probes
(ADR 0170, ADR 0279) · **Related:** [#258](https://github.com/Mainframe-Games/mainframe-engine/issues/258) (an ocean
mode for `WaterMaterial3D`), reversed depth (ADR 0288) · **Decision:** ADR 0299 (reserved, written when this is
accepted)

## Problem

Screen-space reflections (SSR) exist only in refracting water (`WaterMaterial3D.RefractionEnabled` and
`ScreenSpaceReflections`). Walkaway, a colony sim on the engine, has a strategy camera from 25 m to 3600 m (default
2300 m, pitch 15° to 85°, default 48°, 50° field of view). It sets `rendering.waterSsr: High`, and its sea reflects only
the sky: palms, cliffs and buildings on the shore never show in the water. Opaque PBR surfaces such as wet sand, solar
panels and metal have no SSR at all.

### What the code does today

- **The march** (`include/water_scene.slang` `sceneReflection`, ADR 0173, [Water → Screen-space
  reflections](../water.md#screen-space-reflections)). It runs per water pixel inside `Water/WaterScene.vk.frag`. The
  reflected ray is clipped to the near plane, to a distance in metres and to the screen. It is then marched in equal
  screen-space steps against level 1 (half resolution) of the view's scene copy, and refined by bisection. The settings
  are `MeshRenderer.WaterScenePush.SsrSettings` (`MainframeEngine/Src/Rendering/Meshes/MeshRenderer.Water.cs:81`):

  | `rendering.waterSsr` | Steps | Refinements | Distance | Thickness |
  |---|---|---|---|---|
  | `Off` | none: sky only | | | |
  | `Low` (default) | 16 | 4 | 40 m | 0.5 m + 3 % of depth |
  | `High` | 28 | 6 | 60 m | 0.35 m + 3 % of depth |

  A hit's confidence fades over the last 15 % towards the screen edges and over the last 20 % of the march. It also
  fades for rays turning back towards the camera (`facing`: view-space `R.z` from 0 to 0.4) and for roughness from 0.3 to
  0.6. A miss keeps the sky's radiance (`waterSkyReflection`: the radiance cube, occluded by the light probes when a
  volume is baked, ADR 0279).
- **The scene copy** (`MainframeEngine/Src/Rendering/Water/WaterSceneTextures.cs`). It is one `R16G16B16A16_SFLOAT`
  chain per view: rgb is the HDR colour after the opaques, a is the linear view depth in metres (the sky is 60 000 m).
  It has at most `MaxMips` = 6 levels. Level 0 is exact; each further level box-filters the colour and keeps the
  **minimum** depth of its 2 × 2 (`Water/SceneDownsample`). The scene pass is split around it
  (`SplitScenePass`). Water reads it through set 3, binding 0 of the water-scene pipeline layout.
- **No depth pyramid exists apart from that alpha channel.** SSAO (GTAO) reads the prepass depth at half resolution
  without a pyramid. Auto exposure reduces luminance, not depth. The copy's alpha is a minimum-depth (Hi-Z) chain in
  all but name, but it stops at 1/32 resolution, and only views that draw refracting water build it.
- **The depth prepass** (ADR 0163) runs only when an enabled effect needs it (SSAO, TAA, the velocity view) or when
  `ForceDepthPrepass` is set. Its depth is the scene target's own (D32, reversed: 1 is near, ADR 0288). The
  `AfterPrepass` stage runs `Ssao` at order 100 and `ContactShadows` at order 200. There is no normal or roughness
  buffer: lit surfaces are forward-shaded, and GTAO rebuilds normals from depth.
- **Opaque PBR reflections** (`include/lights.slang` `shadeLightsPbr`). The reflection is `iblSpecular(R, roughness)`,
  the sky's radiance cube at a roughness mip, times the split-sum BRDF. With light probes it is occluded by the probes'
  sky visibility along R, with the probes' bounce light where the sky is blocked. There is no reflection-probe node:
  the "sky probe" is the IBL radiance cube.
- **Binding budget** (MoltenVK: 16 samplers per stage). Set 0 has combined image samplers at bindings 2, 3, 4, 5, 6
  and 9. Binding 7 (`terrainMacro`) is a sampled image without a sampler. Binding 8 is the decal uniform block. Water
  adds set 3. The next free set 0 binding is 10.

### What the issue gets right, and what it gets wrong

- **"32 steps + 6 up to 60 m":** wrong. High is 28 + 6 (`SsrSettings`, `docs/design/water.md`, ADR 0173). The doc
  comment on `WaterSsrQuality` says 32 and is stale. Phase 1 fixes the comment.
- **"SSR exists only for refracting water":** right. It also needs `RefractionEnabled`, which Walkaway sets.
- **"At those distances the 60 m march almost never finds the shore":** only partly right. The limit is metres along
  the reflected ray from the water point, not from the camera. A mirror image of an object of height h, seen at a
  depression angle p, needs rays up to **h / sin p** long, whatever the camera distance:

  | Pitch p (screen centre) | Ray for a 20 m palm | Ray for a 40 m building | `facing` | Fresnel (flat water) |
  |---|---|---|---|---|
  | 15° | 77 m | 155 m | 1 | 0.24 |
  | 20° | 58 m | 117 m | 1 | 0.14 |
  | 30° | 40 m | 80 m | 1 | 0.05 |
  | 48° (Walkaway's default) | 27 m | 54 m | 0.83 | 0.021 |
  | 52° | 25 m | 51 m | 0.35 | 0.02 |
  | ≥ 57° | 24 m | 48 m | 0 | 0.02 |

  So at Walkaway's default view, 60 m already reaches objects up to 44 m tall. Three other limits matter more:
  1. **The `facing` fade.** The reflected ray's view-space z is −cos 2p. It points back towards the camera once the
     depression passes 45°. The fade starts there and removes SSR completely by about 57°. With a 50° field of view at
     a 48° pitch, depressions run from 23° at the top of the screen to 73° at the bottom: roughly the lower third of
     the screen has no SSR at all, and it fades out over the band above that. The fade guards against rays that would need surfaces the depth buffer does not hold.
     But a wall facing the camera is on screen, and so is its reflection.
  2. **Fresnel.** Calm water at a 48° view reflects about 2 % of the light. Any reflection, of the sky or of the shore,
     is faint against the water's body colour. A dark tree line shows as a darker band, not as a mirror image.
  3. **Distance** binds only at low pitch, for tall objects: for 20 m palms below about 20° with `High` (60 m) and
     about 30° with `Low` (40 m).

  Raising the distance (phase 1) therefore helps low, cinematic views. It does little at the game's default 48°.
  Phase 2's back-face test replaces the `facing` fade; that is what helps steep views. Phase 1's first task is a
  render test that confirms which limit removes the reflection, before the knob is built.
- **"Hi-Z over the depth pyramid":** there is no named pyramid. The water copy's alpha is one, six levels deep (see
  above).
- **"Opaque PBR has only the sky's reflection probe":** right. That is the IBL radiance cube, with light-probe
  occlusion when a volume is baked.
- **"Godot's `ssr_enabled` on the environment":** here, per-world screen-space settings live on `PostProcessProfile`,
  where SSAO lives (ADR 0169).

## Goals

- **Phase 1:** `rendering.waterSsrMaxDistance` sets the march distance, with the step count scaled to match. Absent,
  every frame is bit-identical to today.
- **Phase 2:** water SSR traces the copy's minimum-depth chain hierarchically (Hi-Z), so the cost no longer grows with
  the distance. The reach goes to the screen edge by default. A back-face test replaces the `facing` fade, so steep
  views keep the reflections of walls that face the camera.
- **Phase 3:** optional SSR for opaque PBR surfaces below a roughness cut-off. It is on per world through
  `PostProcessProfile` and falls back to today's sky and probe reflection. It uses the same Hi-Z trace over a pyramid
  built from the prepass depth.
- Shore objects reflect in calm water at 260 m and 1000 m camera distances. The cost is documented on the reference
  machine (MacBook Pro M5, 3024 × 1898). Managed allocation is 0 B per frame.

## Non-goals

- **Planar reflections.** A second render of the scene, mirrored about the sea plane, is exact at any distance and
  pitch for one flat sea. It costs a second scene pass. Open question 1 asks whether it beats SSR for Walkaway.
- **Reflection-probe nodes** (local cubemaps), and SSR on Blinn-Phong materials, foliage, terrain splat or
  transparent surfaces.
- A G-buffer, or a normal-roughness output of the prepass (see open question 2).
- Screen-space global illumination, and stochastic multi-ray SSR with spatial denoising. One ray per pixel, smoothed
  by TAA, as water does today.
- Changing the water look beyond the reflection. Waves, distance tiling and shore foam are #258's.
- Mobile tiers. A future tier sets `rendering.waterSsr: Off` (the mobile proposal already does).

## Design

### Phase 1: `rendering.waterSsrMaxDistance`

**Caller's view.** In `project.mfproj`:

```json
"rendering": { "waterSsr": "high", "waterSsrMaxDistance": 400 }
```

At run time, `RenderServer.WaterSsrMaxDistance = 400f` does the same, from the next frame.

- `RenderingProjectSettings.WaterSsrMaxDistance` (float, metres). The default is 0, meaning the tier's own distance
  (40 m Low, 60 m High). It is written only when it differs. It must be finite and ≥ 0: the setter throws, and the
  parser reports `rendering.waterSsrMaxDistance` (the `TaaSharpness` pattern). `ProjectSettingsFormat` reads, writes
  and lists it in its known keys. `GameHost` copies it to `RenderServer.WaterSsrMaxDistance`, which passes it to
  `MeshRenderer.WaterSsrMaxDistance`. The editor viewport follows the project, as it does for `waterSsr`.
- `WaterScenePush.SsrSettings(quality, maxDistance)`. A distance of 0, or one at or below the tier's, returns today's
  values exactly. A longer distance d gives:
  - steps = min(⌈base steps × d / tier distance⌉, 64);
  - refinements = tier refinements + 2 (8 at most);
  - the tier's thickness.

  The march takes equal screen-space steps, and a segment's length on screen grows about linearly with d until the
  screen edge clips it. Linear scaling therefore keeps each step's length in pixels until the cap. The cap bounds the
  worst case at 64 + 8 taps per water pixel, against High's 28 + 6. At the cap, steps lengthen, and thin objects far
  along a long ray can be stepped over. That is phase 2's job.
- With `Off`, the distance does nothing.
- The `WaterSsrQuality` doc comment is corrected to 28 + 6.

No shader, binding, pass or frame-order change. The step formula is temporary and phase 2 replaces it. The setting
stays: in phase 2 it caps the trace.

### Phase 2: Hi-Z tracing over the water copy

**Caller's view.** Nothing new to set. `rendering.waterSsr` keeps `Off`, `Low` and `High`. Its tiers now mean
iteration budgets (Low 32, High 64). `waterSsrMaxDistance` 0 now means "to the screen edge".

- **The pyramid is the copy's alpha, made deep enough.** `WaterSceneTextures.MipsFor` builds the full chain down to 1
  pixel on its short side: 11 levels at 3024 × 1898 instead of 6. The extra levels cost little: together they hold
  under 0.03 % of level 0's pixels. Refraction keeps exactly today's look: `WaterScenePush.Refraction.z`, the level the
  refraction blur scales to, becomes `min(MipCount − 1, RefractionLevels − 1)` with `RefractionLevels` = 6.
  `Extra.y` carries the chain's last level to the trace. There are no new images, bindings or passes, and
  `Water/SceneDownsample` already keeps the minimum depth.
- **`include/hiz.slang`, new.** `hizTrace` takes a ray from a view-space origin along a view-space direction and
  returns the hit's screen UV, view depth and confidence. Its ray setup is today's: clipped to the near plane, the
  distance cap and the screen; perspective-correct depth from `z/w` and `1/w` along the projected segment.
  - It starts at the trace's base level (level 1, half resolution, as today), jittered by interleaved gradient noise
    per TAA sample.
  - It steps to the boundary of the current cell. If the ray's depth at the far side is still nearer than the cell's
    minimum depth, it advances and goes up one level. Otherwise it goes down one level without advancing.
  - Below the base level it tests a crossing with today's rule: the surface lies within the depths the step swept,
    less the thickness of 0.35 m + 3 % of the depth. If the ray passes behind the surface by more than the thickness,
    it advances one base cell and goes on.
  - It stops after the tier's iteration budget, and a ray still running is a miss. It is generic over the depth source
    (a Slang interface with `float depthAt(int2 pixel, int level)`), so phase 3 reuses it with another image.
  - A bisection of 4 steps between the last two base-level samples places the hit.
- **The back-face test replaces `facing`.** At a hit, the surface's view-space normal is rebuilt from the base level's
  depth differences (the side that continues the surface, as GTAO does). The hit is kept only where `dot(N, R) < 0`,
  where the ray meets the surface's front, with a short fade at grazing angles. Rays towards the camera that land on a
  camera-facing wall now keep their reflection. Rays that would need a back face miss, and fall back to the sky.
- `sceneReflection` in `include/water_scene.slang` becomes a thin wrapper: `hizTrace` over `sceneCopy`'s alpha, then
  the colour at level `1 + 4 · roughness`, as today. It keeps the edge fade, the end-of-ray fade (over the last 20 %
  of the iteration budget or the distance) and the roughness fade.
- **Frame-order slot:** unchanged. The trace runs per water pixel in the resumed scene pass, after the copy
  (`RenderServer.DrawWorld` → `WaterSceneTextures.SplitScenePass`, frame step 6).

Goldens with refracting water and SSR change on purpose (`water-ssr` and the water-scene scenes). They are re-recorded
on both drivers and inspected.

### Phase 3: SSR for opaque PBR

**Caller's view.**

```csharp
var profile = new PostProcessProfile { SsrEnabled = true, SsrRoughnessCutoff = 0.4f };
worldEnvironment.PostProcess = profile; // WorldEnvironment node; saved with the scene
```

Every PBR surface rougher than the cut-off draws exactly as today. Smoother surfaces replace the sky or probe
reflection with the scene where a ray finds it. `rendering.waterSsr` is the device tier for both water and opaque SSR:
`Off` turns both off, whatever the world asks. Open question 4 covers renaming it.

- **`PostProcessProfile`** gains `SsrEnabled` (default false), `SsrRoughnessCutoff` (default 0.4, 0 to 1; the
  confidence fades from 0.75 × the cut-off up to it) and `SsrMaxDistance` (default 0: to the screen edge). They are
  packed into `PostProcessSettings` and saved only when they differ from the default.
- **`ScreenSpaceReflections`** (`Src/Rendering/Post/ScreenSpaceReflections.cs`, internal, one per post-processed view)
  owns two images:
  - the **pyramid**, `R16_SFLOAT` linear view depth, minimum depth per 2 × 2, from half resolution down to 1 pixel
    (≈ 3.8 MB at 3024 × 1898);
  - the **history**, `R16G16B16A16_SFLOAT` HDR colour at half resolution with 6 levels (≈ 15 MB).

  Both are created on the first enabled frame, recreated on resize through the deletion queue, and shared by the
  frames in flight. Like the water copy, the passes' dependencies order them.
- **`SsrPyramidEffect`**, a `PostEffect` in `AfterPrepass` at order 300, after contact shadows, with
  `Needs = DepthPrepass`. It builds the pyramid from `SceneTextures.Depth` (`Post/SsrPyramidFirst`: reversed D32 →
  linear view depth through `invProjection`, minimum of 2 × 2, into half resolution; then `Post/SsrPyramidDown` per
  level). Enabling SSR turns the prepass on, as SSAO does.
- **`SsrHistoryEffect`**, in `BeforeTonemap` at order 60: after volumetric fog (50), before depth of field (75) and
  TAA (100), so at render resolution. It copies the scene colour into the history's level 0 and box-filters the other
  levels. Next frame's trace reads it.
- **Bindings.** Set 0 binding 10 is `ssrPyramid`, a `SampledImage` read with `Load` only, as binding 7 is. Binding 11
  is `ssrHistory`, also a `SampledImage`: its roughness blur is a manual bilinear of four `Load`s at the level for the
  roughness. Neither adds a sampler. Views without SSR bind 1 × 1 fallbacks. `FrameContext.SetScreenSpaceReflections`
  latches them per frame in `OnBeginFrame`, before the first bind of the view's set, as `SetAmbientOcclusion` does.
  `FrameData` grows by one `float4 ssr` (iteration budget, cut-off, thickness, 1 while the history is valid).
- **The trace in the lit pass.** `include/ssr.slang`'s `screenReflection(worldPos, N, V, R, roughness, fragCoord)`
  runs `hizTrace` over `ssrPyramid`. A hit is reprojected to last frame through `frame.prevViewProjection` and read
  from the history. A hit that was off screen last frame is a miss.
  `shadeLightsPbr` (`include/lights.slang`) replaces its reflection term with `lerp(reflection, ssr.rgb, ssr.a)`
  before the split-sum BRDF, in both the probe and the no-probe branches. The trace sits behind a uniform branch,
  `frame.ssr.w > 0 && roughness < cut-off`, so surfaces above the cut-off and frames without SSR run none of it.
  Surface shaders (ADR 0237) that light through `shadeLightsPbr` get it too.
- **Frame-order slots.** Step 5: the pyramid, after the prepass and SSAO. Step 6: the trace, per pixel in the scene
  pass. After the prepass, the scene pass draws each opaque pixel once, so the trace runs once per visible glossy
  pixel. Step 7: the history copy, in `BeforeTonemap`. Sub-viewports with post-processing run the same effects with
  their own state. Other offscreen views bind the fallbacks.
- **Known limits.**
  - The reflected colour is a frame old, as in Unreal's SSR. Moving objects' reflections trail by one frame, because
    the reprojection uses the camera only, not the velocity buffer.
  - The prepass does not draw the grid or Spine, so opaque SSR does not find them. Water does: it reads the scene
    pass's depth.
  - The first frame and a camera cut show the sky fallback until the history is valid.
- **GPU timing.** The effects get zones named "ssr pyramid" and "ssr history". `RenderServer.SsrGpuMilliseconds` sums
  them. The trace's share is the scene pass's time with SSR on minus off.

### Cost targets (MacBook Pro M5, 3024 × 1898, render scale 1, MoltenVK, p50 over ≥ 600 frames)

These are targets to measure against, not measurements. Phase 1 first records today's `High` cost: the scene pass's
GPU time with `waterSsr: High` minus `Off`, with water on ≥ 50 % of the screen.

| Phase | What | Target |
|---|---|---|
| 1 | water SSR with `High` and `waterSsrMaxDistance` 400 | ≤ 2 × today's `High` |
| 2 | Hi-Z water SSR, no distance cap, `High` | ≤ today's `High` |
| 2 | the 5 extra chain levels | ≤ 0.05 ms |
| 3 | `ssr pyramid` + `ssr history` | ≤ 0.25 ms together |
| 3 | the trace, glossy surfaces on 50 % of the screen | ≤ 1.0 ms |
| 3 | SSR off, every PBR scene | the scene pass unchanged within noise |

If a phase misses its target, the owner decides between a half-resolution trace, a lower iteration budget, or
accepting the cost.

## Scenarios

### Phase 1

- Given a project without `waterSsrMaxDistance`, when it is loaded and saved, then the setting is 0, the key is not
  written, and the push block's `Ssr` equals today's for `Low` and `High`. Test:
  `WaterSceneTests.TheWaterSsrMaxDistanceSettingRoundTrips`.
- Given `waterSsr: High` and `waterSsrMaxDistance: 400`, when the push block is built, then it carries 64 steps, 8
  refinements, 400 m and 0.35 m. Test: `WaterSceneTests.SsrStepsScaleWithTheMaxDistance`.
- Given `waterSsrMaxDistance: 30` with `High` (shorter than the tier's 60 m), when the push block is built, then it
  equals `High`'s exactly. Test: `WaterSceneTests.ShorterDistancesKeepTheTier`.
- Given `"waterSsrMaxDistance": -1` or `NaN`, when the project is parsed or the property set, then it fails and names
  `rendering.waterSsrMaxDistance`. Test: `WaterSceneTests.TheWaterSsrMaxDistanceRejectsNegativeAndNaN`.
- Given a calm refracting sea with a bright emissive 60 m red tower on its shore, the camera 260 m away at a 20°
  pitch, when SSR is `High` with no distance set, then the top of the tower's mirror image is missing (its rays need
  ≈ 175 m). When `waterSsrMaxDistance` is 250, then the whole mirror image shows: red with SSR, not red without. Test:
  `WaterSsrFarTests.TheDistanceReachesTallObjectsAtLowPitch` (`water-ssr-far`, `--count 1`).
- Given the same sea at 260 m and 1000 m and Walkaway's 48° pitch, when SSR is `High`, then the test records, without
  asserting, which pixels of the mirror image the march finds. This is the diagnosis of the issue's claim, and its
  result goes into the PR. Test: `WaterSsrFarTests.DiagnoseTheStrategyView` (`water-ssr-far`, `--count 2` and `3`).

### Phase 2

- Given a 3024 × 1898 scene target, when the copy is created, then it has 11 levels, and refraction's blur still
  scales to level 5. Test: `WaterSceneTests.TheCopyIsAFullDepthChain` (`MipsFor`, `WaterScenePush.For`).
- Given the `water-ssr` pillar scene, when SSR is on, then the pillar's mirror image is red, and away from it the water
  is not. Tests: `WaterSceneTextureTests.ScreenSpaceReflectionsShowThePillar` and
  `ScreenSpaceReflectionsSurviveTheTaaReactiveMask`, unchanged, with re-recorded goldens.
- Given the far sea at 260 m and at 1000 m and a 48° pitch, when SSR is `High` with no distance set, then the tower's
  camera-facing wall reflects in the lower half of the screen too, where the `facing` fade used to remove it. Tests:
  `WaterSsrFarTests.ShoreReflectsAt260m` and `ShoreReflectsAt1000m`.
- Given a thin wall seen edge-on, whose mirror image would show its back face, when SSR is `High`, then that part
  shows the sky fallback, not a smear of the wall's front. Test: `WaterSsrFarTests.BackFacesFallBackToTheSky`
  (`water-ssr-far`, `--count 4`).
- Given the far sea at 2300 m (Walkaway's default distance), when SSR is `Low` and then `High`, then each frame's
  trace stays within its iteration budget, and the cost lands in the doc's table. Test: the GPU-time run in the
  Testing section, not an assertion.

### Phase 3

- Given a world whose `PostProcessProfile` leaves SSR off, when any scene renders, then it is bit-identical to before
  phase 3, and no prepass is forced. Test: the whole render suite's goldens, plus
  `SsrOpaqueTests.SsrOffForcesNoPrepass`.
- Given a `PostProcessProfile` with `SsrEnabled` and a cut-off of 0.5, when it is saved and loaded, then the values
  round-trip, and a default profile writes neither. Test: `PostProcessProfileTests.SsrSettingsRoundTrip`.
- Given a smooth metal floor (roughness 0.1) and a bright red pillar, with `SsrEnabled`, when the frame renders, then
  the floor shows the pillar's red mirror image where the pillar's reflection falls. Test:
  `SsrOpaqueTests.OpaqueSsrReflectsBelowTheCutoff` (`ssr-opaque`, golden + self-check).
- Given the same floor at roughness 0.8 (above the cut-off), when SSR is on, then the floor's pixels equal the SSR-off
  frame's. Test: `SsrOpaqueTests.RoughSurfacesKeepTheProbeReflection`.
- Given SSR on and the first frame after a camera cut, when the frame renders, then the reflection is the sky or probe
  fallback, never stale history. Test: `SsrOpaqueTests.NoHistoryFallsBackToTheSky`.
- Given `rendering.waterSsr: Off` and a world with `SsrEnabled`, when the frame renders, then neither SSR effect runs.
  Test: `SsrOpaqueTests.TheDeviceTierTurnsOpaqueSsrOff`.
- Given a post-processed `SubViewport` with SSR beside the main view, when both render, then each traces its own
  pyramid and history. Test: `SsrOpaqueTests.SubViewportsKeepTheirOwnHistory` (`ssr-opaque`, `--count 2`).

## Testing

- **Render tests.** New scenes in `Tests/MainframeEngine.RenderTests.Host/Scenes/WaterScenes.cs`:
  - `water-ssr-far`: a 4 km calm refracting sea, a sloped shore, bright emissive 60 m towers (wide enough to cover
    ≥ 8 half-resolution pixels at 1000 m on CI's 320 × 240), a thin edge-on wall, a procedural sky. `--count` picks
    the camera: 260 m at 20°; 260 m at 48°; 1000 m at 48°; the back-face view.
  - `ssr-opaque` (phase 3, a new `SsrOpaqueScene`): a glossy metal floor, a rough strip, a red pillar.

  Self-checks compare SSR-on and SSR-off frames over the mirror-image pixels, with goldens on `moltenvk` and
  `lavapipe`. The scene checks must hold at the Mac's 640 × 480 and CI's 320 × 240.
- **Validation and allocation gates.** Every new scene passes the validation gate. The 0 B allocation gate runs with
  the camera moving and TAA on: `water-ssr-far --count 3` in phase 2, `ssr-opaque` in phase 3.
- **Goldens.** Phase 1 changes none. Phase 2 re-records the refracting-water goldens. Phase 3 changes none while SSR
  is off. A person inspects the PNGs before committing (`just golden-update`).
- **Unit tests.** `WaterSceneTests` covers the push block, the setting and `MipsFor`. `PostProcessProfileTests` covers
  the profile. A `FrameContext` binding-count test covers set 0's samplers staying ≤ 16 with bindings 10 and 11,
  including water's set 3 and terrain splat.
- **Cost.** GPU zones on the M5 at 3024 × 1898: the scene pass's GPU time (the profiler's pass-level zone) with SSR on
  and off, and `ssr pyramid` and `ssr history`. The numbers go into
  [Water](../water.md#screen-space-reflections) and [Post-processing](../post-processing.md). It runs on a quiet
  machine, as the benchmarks do.

## Human checklist

- [ ] Walkaway at 260 m, 1000 m and 2300 m, at 20°, 48° and 70° pitch: shore palms and buildings read in the water,
      with no smears, popping at the screen edges, or shimmer under TAA (phases 1 and 2).
- [ ] The Forest's pond and stream after phase 2: reflections at least as good as before, with no new streaks.
- [ ] Opaque SSR on wet sand, solar panels and a metal floor in motion: no ghosting worse than a frame's trail, and no
      visible seam at the roughness cut-off (phase 3).
- [ ] The re-recorded goldens' PNGs (phase 2).

## Task list

- [ ] **Phase 1, diagnosis.** Build the `water-ssr-far` scene and `DiagnoseTheStrategyView`. Record today's `High`
      cost on the M5. Report which limit hides the shore at 48° (distance, `facing`, Fresnel or resolution) on the
      issue, and to the owner before building the knob.
- [ ] **Phase 1, the knob.**
  - `RenderingProjectSettings.WaterSsrMaxDistance`, `ProjectSettingsFormat` (read, write, known keys), `GameHost`,
    `RenderServer.WaterSsrMaxDistance`, `MeshRenderer.WaterSsrMaxDistance`, `WaterScenePush.SsrSettings(quality,
    maxDistance)`.
  - Correct the `WaterSsrQuality` comment.
  - The phase 1 scenarios' tests.
  - Docs: `water.md` (SSR), `project-and-gamehost.md` (settings).
  - Walkaway sets the distance after the next engine release.
- [ ] **Phase 2.**
  - `MipsFor` to the full chain; `RefractionLevels`; `Extra.y`.
  - `include/hiz.slang` (`hizTrace`, the back-face test).
  - `sceneReflection` over it; the tiers as iteration budgets; `waterSsrMaxDistance` 0 = the screen edge.
  - Refresh the `.spv` files and `shaders.lock`. Re-record the goldens.
  - Phase 2's tests and the cost run.
  - ADR 0299. Docs: `water.md`, `post-processing.md` (the water scene copy).
- [ ] **Phase 3.**
  - `PostProcessProfile` SSR properties and `PostProcessSettings` packing.
  - `ScreenSpaceReflections`, `SsrPyramidEffect`, `SsrHistoryEffect`.
  - `PostEffectOrder.SsrPyramid` (300, `AfterPrepass`) and `SsrHistory` (60, `BeforeTonemap`).
  - Shaders `Post/SsrPyramidFirst`, `Post/SsrPyramidDown` and `Post/SsrHistoryCopy` (the downsample reuses the box
    filter); `include/ssr.slang`; the `shadeLightsPbr` change.
  - `FrameContext` bindings 10 and 11 and `SetScreenSpaceReflections`; the `FrameData` `ssr` row.
  - Registration in `VulkanRenderer.RegisterPostEffects` and `SubViewportPost`.
  - `RenderServer.SsrGpuMilliseconds`; the dev overlay's profiler shows the zones.
  - The `ssr-opaque` scene and phase 3's tests; the cost run.
  - Docs: `post-processing.md` (stages, scene textures, bindings), `rendering-features.md`, `lighting.md`
    (reflections), the docs site's landing page and the README (a feature with screenshots), AGENTS.md's structure.

## Open questions

1. **Planar reflections for a flat sea** (owner). Walkaway's sea is one 40 km plane. A mirrored second scene pass at
   half resolution, culled to the shore, is exact at every distance and pitch, including what is off screen and back
   faces. Its cost is roughly a second, cheaper scene pass. SSR is cheaper and general, but limited to what the screen
   shows. Is SSR the right tool for the game's sea, or should #258's ocean mode bring planar reflections instead?
2. **Opaque SSR inline or as a pass** (owner). This proposal traces inside the forward lit shader, against last
   frame's colour, with no new attachments. It mirrors ADR 0173's choice for water, and it gets the true
   normal-mapped normal and roughness. The alternative is Godot's Forward+ way: the prepass writes a normal-roughness
   buffer (every prepass pipeline changes, and they must sample normal maps and ORM), then a half-resolution SSR pass
   is composited. That pass is cheaper per pixel and can denoise, but costs bandwidth and a larger change. Inline
   adds the trace to every PBR shader's register budget, behind a uniform branch. The phase 3 cost run shows whether
   occupancy suffers with SSR off. If it does, the fallback is a pipeline variant per world setting.
3. **Phase 2's default reach** (owner). With Hi-Z, the trace can go to the screen edge at no extra cost per step. That
   changes the Forest's look (more distant trees reflect). Keep 40 m / 60 m as the default and let games opt in with
   `waterSsrMaxDistance`, or default to the screen edge?
4. **One tier for both** (owner). Phase 3 reuses `rendering.waterSsr` as the device tier for opaque SSR. Rename it to
   `rendering.ssr` (`SsrQuality`), with a project-file migration and the old name read through it, or keep the name?
5. **Is phase 1 worth shipping alone** (owner, after the diagnosis task)? If the diagnosis shows that `facing` and
   Fresnel, not distance, hide Walkaway's shore at 48°, the knob helps only low cinematic views. Phase 2 could come
   first, keeping `waterSsrMaxDistance` as its cap.
6. **Fresnel at strategy pitch** (owner, art). At 48°, calm water reflects about 2 %, so even perfect SSR shows a
   faint image. Does Walkaway want a stylised reflection boost? `WaterMaterial3D.ReflectionStrength` exists. If it
   needs one that lifts F0 with distance, that belongs to #258's ocean mode, not here.

## Related

- Issue [#259](https://github.com/Mainframe-Games/mainframe-engine/issues/259) (this);
  [#258](https://github.com/Mainframe-Games/mainframe-engine/issues/258), an ocean mode for `WaterMaterial3D`. Its
  shore foam from the scene depth reads the same copy. Its wave normals feed the same trace, and the back-face test
  matters more on steep wave faces.
- [ADR 0173](../../../memory/decisions/0173-water-scene-copy-refraction-ssr-falls.md): the scene copy and today's
  march, and why it runs inside the water shader.
- [ADR 0163](../../../memory/decisions/0163-post-processing-stages-prepass-motion-vectors.md): post stages and the
  prepass. [ADR 0165](../../../memory/decisions/0165-ssao-gtao.md): GTAO, normals from depth.
  [ADR 0166](../../../memory/decisions/0166-taa.md): TAA, which smooths the jittered trace.
- [ADR 0170](../../../memory/decisions/0170-light-probe-volume.md) and
  [ADR 0279](../../../memory/decisions/0279-water-sky-reflection-under-probes.md): the fallback reflection under
  probes. [ADR 0255](../../../memory/decisions/0255-pbr-is-the-default-shading.md): PBR as the default.
  [ADR 0288](../../../memory/decisions/0288-reversed-z.md): reversed depth, which the phase 3 pyramid linearises.
- [Water](../water.md#screen-space-reflections), [Post-processing](../post-processing.md),
  [Rendering features](../rendering-features.md).
