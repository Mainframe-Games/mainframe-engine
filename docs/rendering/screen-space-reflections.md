# Screen-space reflections

**Decision:** [ADR 0299](../../memory/decisions/0299-hi-z-screen-space-reflections.md) · **Issue:**
[#259](https://github.com/Mainframe-Games/mainframe-engine/issues/259) · **Related:** [Water](../worlds/water.md#screen-space-reflections)
(ADR 0173: the scene copy), [Post-processing](post-processing.md) (ADR 0163: the prepass and the stages),
[Lighting](lighting.md) (the sky's and the probes' reflection these replace)

Screen-space reflections (SSR) show what is on screen in reflective surfaces. Two users share one trace:

- **Refracting water** (`WaterMaterial3D.RefractionEnabled`), on by default at the `Low` tier.
- **Opaque PBR surfaces** smoother than a roughness cut-off, opt-in per world through `PostProcessProfile.SsrEnabled`.

Both trace the reflected ray hierarchically over a minimum-depth (Hi-Z) chain, `include/hiz.slang`. A miss keeps the
reflection the surface had without SSR: the sky's radiance cube, occluded by the light probes when a volume is baked,
or inside a [reflection probe](reflection-probes.md)'s box that probe's capture (ADR 0307).

## Settings

```json
"rendering": { "waterSsr": "high", "waterSsrMaxDistance": 0 }
```

```csharp
worldEnvironment.PostProcess = new PostProcessProfile { SsrEnabled = true, SsrRoughnessCutoff = 0.4f, SsrMaxDistance = 0f };
```

| Setting | Where | Default | What it does |
|---|---|---|---|
| `rendering.waterSsr` | `project.mfproj`, `RenderServer.WaterSsr` | `Low` | The device tier for water **and** opaque SSR: `Off` turns both off; `Low` traces within 32 iterations (thickness 0.5 m), `High` within 64 (0.35 m) |
| `rendering.waterSsrMaxDistance` | `project.mfproj`, `RenderServer.WaterSsrMaxDistance` | 0 | Caps water's trace, in metres along the reflected ray; 0 traces to the screen edge. Finite and ≥ 0 |
| `SsrEnabled` | `PostProcessProfile` (`ssr_enabled` in Godot) | false | Opaque SSR for the world; turns the depth prepass on |
| `SsrRoughnessCutoff` | `PostProcessProfile` | 0.4 | Surfaces this rough keep the sky's or the probes' reflection; SSR fades in from 0.75 × the cut-off down |
| `SsrMaxDistance` | `PostProcessProfile` | 0 | Caps the opaque trace in metres; 0 traces to the screen edge |

The profile's settings are saved only when they differ from the default, and they never turn the post tonemap pass on
(`PostEffectSettings.PostTonemap` ignores them, as it ignores SSAO's).

## The trace (`include/hiz.slang`)

`hizTrace` takes a view-space origin and direction and returns the hit's screen UV, where along the ray it lies, the
share of the budget it used and a confidence.

- **Ray setup.** The ray is clipped to the near plane, to the distance cap (the far plane when the cap is 0) and to the
  screen. It is walked in level-0 pixels with `z/w` and `1/w`, so depth is interpolated perspective-correctly.
- **Walk.** From the base level (1, half resolution) the ray steps to the far side of its cell. If its depth there is
  still nearer than the cell's minimum depth, it advances and goes up one level. Otherwise it goes down one level
  without advancing.
- **Hit.** At the base level, a step that crosses the surface within a thickness (the tier's + 3 % of the depth) is a
  hit. A ray that passes behind the surface by more goes on. A ray still running after the tier's iteration budget is
  a miss. The start is jittered per pixel by interleaved gradient noise, and TAA smooths the result.
- **Placement.** Four bisection steps between the hit step's ends place the hit.
- **Back-face test.** The surface's view-space normal at the hit is rebuilt from the base level's depths (the side
  that continues the surface, as GTAO does). The hit counts only where the ray meets the surface's front
  (`dot(N, R) < 0`), fading over grazing angles. Rays that would need a back face, which the depth buffer does not
  hold, miss and fall back to the sky.
- **Leaving the surface (opaque only).** A surface the ray starts on is in the opaque chain itself, so it would be the
  first crossing. With `passBackFaces`, a crossing whose rebuilt normal faces along the ray is passed, not a hit.

The depth source is a Slang interface (`IHizDepth.depthAt(texel, level)`), so both users share the code.

## Water

Water traces its scene copy's alpha, the linear view depth after the opaques (ADR 0173). The copy is a full chain,
down to 1 texel (11 levels at 3024 × 1898). Refraction still blurs over the first six levels (`RefractionLevels`), so
its look is unchanged. The reflected colour is the copy's at level `1 + 4 · roughness`, so water reflects this frame's
opaques. Its fades are the edge of the screen, the last 20 % of the budget or of the distance cap, and the material's
own roughness from 0.3 to 0.6. The roughness the water is lit with, which an ocean widens far away by the slope variance
filtering drops (Toksvig), only blurs the colour: fading by it left a distant sea only the sky's reflection (issue
#298). The trace runs per water pixel in the resumed scene pass (frame step 6). [Water](../worlds/water.md#screen-space-reflections)
has the details and the strategy-distance diagnosis.

## Opaque PBR

`ScreenSpaceReflections` (`Src/Rendering/Post/ScreenSpaceReflections.cs`) owns one image per post-processed view:
a two-layer `R16G16B16A16_SFLOAT` array, at half the render resolution, with every level down to 1 texel. It is bound
at set 0 binding 10 (`ssrScene`, a sampled array read with `Load`). The trace runs once per half-resolution texel in a
pass of its own; the lit shaders only upsample its result.

- **Layer 0 alpha: this frame's Hi-Z pyramid.** `SsrPyramidEffect` runs in `AfterPrepass` at order 300, after SSAO and
  contact shadows. `Post/SsrPyramidFirst` takes the nearest of each 2 × 2 of the prepass depth, linearised through the
  projection (the sky is 60 000 m). `Water/SceneDownsample` keeps the minimum for each further level. Both write alpha
  only (`BlendMode.AlphaOnly`).
- **Layer 0 rgb: last frame's colour.** `SsrHistoryEffect` runs in `BeforeTonemap` at order 60, after the volumetric
  fog and before depth of field and TAA, so at render resolution. `Water/SceneDownsample` box-filters the lit scene into
  every level. It writes RGB only (`BlendMode.RgbOnly`).
- **Layer 1: the trace.** `SsrTraceEffect` runs in `AfterPrepass` at order 310, after the pyramid. `Post/SsrTrace`
  takes, per half-resolution texel, the nearest of its 2 × 2 prepass pixels (the one the pyramid kept), its position
  and its normal from the full-precision prepass depth (the neighbours on the side that continues the surface, as GTAO
  does). It traces the reflected ray over layer 0's pyramid (chain level k is trace level k + 1, `passBackFaces` on),
  reprojects the hit through last frame's view-projection and reads layer 0's history there. It writes the colour
  times the confidence in rgb and the confidence in alpha (the edge, budget and cap fades included).
  `Post/SsrResolveDown` box-filters it into every level. Its pipeline layout is the lit shaders' (set 0 the view's
  frame set, as the volumetric fog's march) plus layer 0 and the prepass depth in sets 1 and 2; it never reads
  binding 10, whose layer 1 it writes.
- **The lit pass.** `include/ssr.slang`'s `screenReflection` reads layer 1 at level `4 · roughness`, four texels
  weighted bilinearly and by depth: a texel whose layer 0 depth differs from the shaded point's by more than 10 % (plus
  10 cm) drops out, so edges do not bleed. It divides out the confidence and fades by roughness. `shadeLightsPbr`
  replaces its reflection term with `lerp(reflection, ssr.rgb, ssr.a)` before the split-sum BRDF, in both the probe
  and the no-probe branches. Only shaders that define `MF_SCREEN_REFLECTIONS` include it: `Mesh/Mesh.vk.frag`
  (`StandardMaterial3D`) and spatial surface shaders. Foliage, impostors and terrain do not.
- **Shared with SSGI.** [Screen-space global illumination](screen-space-gi.md) reads the same history, so the pyramid and
  the history also run when only that is on, without the trace.
- **Binding.** `FrameContext.SetScreenReflections` latches the chain per view and frame in the pyramid's
  `OnBeginFrame`, as `SetAmbientOcclusion` does. It binds only when layer 0's rgb holds the previous frame's colour at
  this size; the trace runs only then. Otherwise (the first frame, after a resize, after SSR is switched on) the view
  binds a 1 × 1 fallback array (binding 7's) and `FrameData.ScreenReflections.w` is 0. `FrameData` grew by
  `ScreenReflections` (iterations, thickness, distance cap, the chain's levels) and `ScreenReflectionsFade` (the
  roughness fade), to 848 bytes with the clouds' rows (ADR 0297).
- **Views.** Sub-viewports with post-processing register the same effects, each with its own chain and history. Other
  offscreen views bind the fallback.
- **GPU timing.** The passes have the zones "ssr pyramid", "ssr trace" and "ssr history";
  `RenderServer.SsrGpuMilliseconds` sums them. The upsample's share is the scene pass's time with SSR on minus off.

### Binding budget

One binding, not a depth pyramid, a history and the reflections apart, because the layout counts for every pipeline
with set 0, and the cloud field (binding 12, ADR 0297) took the last free slot. Refracting water and terrain splat bind
a lean variant of set 0 without its sampled images, bindings 7 and 10 (`FrameContext.LeanSetLayout`, written alongside
the normal set; neither shader reads them), so water's scene copy in set 3 (the chain and the fp32 depth, ADR 0298) and
the splat set's five arrays (the height array, ADR 0301) stay within 16 sampled images, the limit of MoltenVK and the
Android baseline. `MeshRenderer` binds the lean set 0 for water-scene and splat runs and the normal one after them.

| Fragment stage | Sampled images | Samplers |
|---|---|---|
| Mesh (`StandardMaterial3D`, spatial shaders) | 16 | 12 |
| Terrain splat (lean set 0) | 15 | 13 |
| Refracting water (lean set 0, plus set 3) | 16 | 13 |

`ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget` checks these counts. The mesh and water stages are at
the limit: a new per-view texture needs a slot freed first.

### Known limits

- The reflected colour is a frame old. Moving objects' reflections trail by one frame, because the reprojection uses
  the camera only, not the velocity buffer.
- The prepass does not draw the grid or Spine, so opaque SSR does not find them. Water does: it reads the scene pass's
  depth.
- The first frame and the frame SSR is switched on show the fallback reflection.
- With `Low`, long grazing rays near the camera (a floor reflecting a wall far up the screen) can run out of
  iterations. Those texels keep the fallback reflection in a noise pattern that TAA softens. `High` covers them.
- The trace's normal comes from depth, so normal maps do not bend the reflection (their lighting still applies), and
  a surface narrower than a half-resolution texel reflects along its neighbours' normal.
- The trace is at half resolution: reflections are softer than the surface, and a thin edge between two depths can
  keep the fallback for a pixel.

## Cost

MacBook Pro M5, 3024 × 1898 (`--size 1512x949 --hidden`, content scale 2), render scale 1,
MoltenVK, GPU zones, mean over 700 frames after 60 warm-up frames.

Medians of 3–4 interleaved runs each; other sessions shared the machine (load average 6–35), so differences under about
0.5 ms are noise. The water and opaque rows were measured again after merging the clouds (ADR 0297), block compression
(ADR 0301) and the copy's fp32 depth (ADR 0298), on 2026-12-16, with the GPU to itself (load average 6–13). Scenes: `water-ssr-far` at 2300 m and 48° (the sea on most of the screen, counts 10–13), `ssr-opaque`
(a glossy floor on about 45 % of the screen, counts 0, 1 and 5).

| What | Measured | Proposal's target |
|---|---|---|
| Water, ADR 0173's march: scene pass with `Off` / `High` / `High` + `waterSsrMaxDistance` 400 | 5.1–5.7 / 6.0 / 9.3–10.1 ms | phase 1: ≤ 2 × `High`, **missed** (the formula was replaced) |
| Water, Hi-Z to the screen edge: scene pass with `Off` / `Low` / `High` | 5.6–6.2 / 6.1–6.3 / 6.0–6.1 ms | ≤ the old `High`: met |
| The water chain's extra levels | below the noise | ≤ 0.05 ms |
| `ssr pyramid` + `ssr history` | 0.34 ms (`Low`), 0.29 ms (`High`) | ≤ 0.25 ms: **missed narrowly** |
| `ssr trace`, half resolution | `Low` 1.55 ms, `High` 1.83 ms | ≤ 1.0 ms: **missed** |
| All of opaque SSR: prepass, chain, trace and scene pass, against SSR off (scene pass 5.9 ms) | `Low` +0.2 ms (6.1), `High` +0.25 ms (6.1) | — |
| The first, inline trace (scene pass with SSR on minus off) | `Low` 5.5 ms, `High` 7.5 ms | replaced |
| SSR off, `MF_SCREEN_REFLECTIONS` compiled into `Mesh.vk.frag` vs not | 5.24 vs 5.53 ms (6 alternating runs each): no cost left (the inline trace cost 0.3 ms) | unchanged within noise: met |

SSR turns the depth prepass on, which in this scene saves the scene pass more (5.9 to 3.7–3.9 ms, the upsample
included) than the prepass costs (0.26 ms), so the whole effect costs about 0.25 ms over SSR off (1 ms before the merge,
when SSR off's scene pass measured 5.3 ms: the saving depends on the scene's overdraw).

The trace walks far more cells than water's: a ray leaving a floor at a grazing angle stays close above it, and the
coarse cells of a minimum-depth chain hold the floor's nearer rows, so the walk stays at the finest levels for much of
the ray. Water's rays mostly climb to the sky and leave the screen within a few levels. The first version traced
inline per glossy pixel at full resolution (5.5–7.5 ms); the owner chose the half-resolution pass, a quarter of the
rays, which leaves the trace at 1.55–1.85 ms.

## Tests

- `WaterSsrFarTests` (`water-ssr-far`): shore objects reflect at 260 m and 1000 m at 48°, a tall tower's top at 20°
  (capped at 60 m it is gone), a canopy's back face does not smear, a lagoon of the ocean's default material mirrors a
  lit tower from a camera 30 m up (issue #298), and the trace allocates 0 B per frame.
- `SsrOpaqueTests` (`ssr-opaque`): a glossy metal floor reflects a glowing slab with SSR on (golden) and not with it
  off; a rough strip keeps the sky; the frame SSR turns on keeps the sky (no history) and three frames later reflects;
  a sub-viewport reflects its own world (its own history); 0 B per frame with TAA and a moving camera.
- Unit tests: `PostProcessingTests.SsrOffForcesNoPrepass`, `TheDeviceTierTurnsOpaqueSsrOff`,
  `PostProcessProfileTests.SsrSettingsRoundTrip`, `WaterSceneTests` (the chain's depth, the tiers, the distance
  setting), the binding budget above.

## Changes from the proposal

The proposal was `docs/design/future/screen-space-reflections.md` (PR #269); all three phases shipped in one PR.

- **One combined image at set 0 binding 10**, not a depth pyramid at 10 and a history at 11: two images would put
  refracting water at 17 sampled images. After the cloud field took binding 12, even one would: water binds a set 0
  variant without bindings 7 and 10 (with #281's fp32 depth, dropping 10 alone left 17). Alpha is the pyramid, rgb the history, each written with a colour mask
  (`BlendMode.AlphaOnly`, the new `BlendMode.RgbOnly`; a blend with a zero factor would keep a NaN the new image
  started with). There is no `Post/SsrPyramidDown` or `Post/SsrHistoryCopy`: both halves reuse `Water/SceneDownsample`.
- **The history has every level**, not 6: it shares the pyramid's image.
- **`FrameData` grew by two `float4`s** (`ScreenReflections`, `ScreenReflectionsFade`), not one: the distance cap and
  the fade did not fit beside the budget, thickness and level count.
- **`passBackFaces`.** The proposal's trace would hit an opaque surface's own texels first (the water surface is not in
  its copy, so water never did). Opaque traces pass crossings whose normal faces along the ray.
- **The device tier reaches the effects as `PostEffectSettings.SsrQuality`** (`IPostProcessHost.SsrQuality` for the
  main view).
- **The phase 1 step formula** shipped, was measured, then was replaced by phase 2 in the same PR; only the setting,
  now a cap, remains. It missed its ≤ 2 × `High` target (see [Cost](#cost)).
- **Half-resolution trace in its own pass**, not inline in the lit shader: the inline trace measured 5.5–7.5 ms
  against the 1.0 ms target, so the owner chose a half-resolution pass (`SsrTraceEffect`, `Post/SsrTrace`) whose result
  the lit shaders upsample with depth-aware weights. The normal comes from depth, so normal maps do not bend the
  reflection. The trace is now 1.55–1.85 ms, still over the target ([Cost](#cost)).
- **Two layers at binding 10:** the traced reflection is layer 1 of the chain, so the binding count is unchanged.
- **The editor viewport** lives in mainframe-editor now (ADR 0289): it is not changed here.
- Open questions, all taken as the proposal recommended or, without a recommendation, keeping today's look:
  1. Planar reflections: no; SSR as designed. #258's ocean mode can still bring them.
  2. Against last frame's colour, as designed; traced at half resolution in its own pass rather than inline (above).
  3. Default reach: the screen edge (0), as designed.
  4. The tier keeps its name, `rendering.waterSsr`.
  5. Phase 1 did not ship alone: the three phases are one PR, and phase 1's diagnosis set phase 2's fades.
  6. No Fresnel boost here; it belongs to #258.
