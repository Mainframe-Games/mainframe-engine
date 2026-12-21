# ADR 0299 — Screen-space reflections: one Hi-Z trace for water and opaque PBR, to the screen edge, with a back-face test

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/rendering/screen-space-reflections.md, docs/worlds/water.md#screen-space-reflections,
  docs/rendering/post-processing.md

## Context

Walkaway (a colony sim on the engine) sets `rendering.waterSsr: High` and looks at its sea from 260 m to 3600 m at a 48°
pitch. Its shore never reflected (issue #259). ADR 0173's water march took equal screen-space steps up to 40 m (Low) or
60 m (High), and faded out rays that turn back towards the camera (`facing`). Opaque PBR surfaces had only the sky's
radiance cube, occluded by the light probes. The proposal (PR #269) planned three phases: a distance setting, a Hi-Z
trace for water, and opt-in SSR for opaque PBR.

The phase 1 diagnosis (`water-ssr-far`) showed that distance was not the main limit at the game's pitch:

- At 260 m and 48°, the lower third of the screen (57°–63° down) had no SSR at any distance: `facing` was 0–0.08 there.
- Distance cut off only tall objects at a low pitch: a 60 m tower's top at 20° needs rays of 59–108 m.
- Fresnel at 48° is about 2 %, so only bright objects read in flat water whatever SSR finds.

The extended equal-step march with `waterSsrMaxDistance` 400 cost 9–10 ms of scene pass on the M5 at 3024 × 1898,
against 6 ms for High: well past the proposal's ≤ 2 × target.

## Decision

- **One hierarchical trace, `include/hiz.slang` `hizTrace`, generic over the depth source** (`IHizDepth`). It walks a
  minimum-depth chain from level 1. It goes up a level while the ray stays in front of a cell's nearest depth and down
  otherwise. A crossing within a thickness at level 1 is a hit, placed by 4 bisection steps. The tiers become iteration
  budgets: Low 32, High 64.
- **A back-face test replaces `facing`.** The hit's normal is rebuilt from the depths, and a hit counts only where the
  ray meets the surface's front. Rays that turn back towards the camera onto a camera-facing wall keep their
  reflection. Rays that would need a back face miss and keep the sky.
- **The default reach is the screen edge.** `rendering.waterSsrMaxDistance` (0 by default) caps it in metres along the
  ray. The phase 1 step-scaling formula was measured and then removed in favour of this cap.
- **The water copy is a full chain** (down to 1 texel, 11 levels at 3024 × 1898). Refraction still blurs over the first
  six levels, so its look is unchanged.
- **Opaque SSR is opt-in per world:** `PostProcessProfile.SsrEnabled`, `SsrRoughnessCutoff` (0.4) and `SsrMaxDistance`
  (0 = screen edge).
  - It traces at half resolution in a pass of its own, `SsrTraceEffect` (AfterPrepass, 310; the owner's choice after
    the inline trace missed its cost target), one ray per half-resolution texel with the normal rebuilt from the
    full-precision prepass depth.
  - It traces a Hi-Z pyramid of the prepass depth, built by `SsrPyramidEffect` (AfterPrepass, 300).
  - It reads last frame's colour at the reprojected hit. `SsrHistoryEffect` (BeforeTonemap, 60) writes that colour.
  - `shadeLightsPbr` reads the result with a depth-aware upsample at a roughness level, behind a uniform branch, only
    in shaders that define `MF_SCREEN_REFLECTIONS` (`Mesh.vk.frag` and spatial shaders). The roughness fade and the
    sky or probe fallback apply there.
  - Opaque traces pass crossings whose normal faces along the ray (`passBackFaces`), so a ray leaves the surface it
    starts on.
- **One image at set 0 binding 10** holds all of it: a two-layer `R16G16B16A16_SFLOAT` half-resolution full chain.
  Layer 0's alpha is the pyramid and its rgb the history; layer 1 is the traced reflection (colour × confidence,
  confidence), box-filtered down the chain for rough surfaces.
  - Each half writes with a colour mask, never a blend: a blend's zero factor keeps a NaN.
  - The binding only goes live when the rgb holds the previous frame's colour at this size. Until then it is a 1 × 1
    fallback and `FrameData.ScreenReflections.w` is 0.
  - `FrameData` grows by two `float4`s (to 848 bytes with the clouds' rows, ADR 0297).
  - Refracting water and terrain splat bind a lean set 0 without its sampled images, bindings 7 and 10
    (`FrameContext.LeanSetLayout`; neither reads them): with the cloud field at binding 12, the copy's fp32 depth (ADR
    0298) and the splat height array (ADR 0301), the full set 0 would put water at 18 sampled images and terrain at 17.
- **`rendering.waterSsr` is the device tier for both** (budget and thickness), and `Off` turns opaque SSR off too. The
  name stays.

## Ruled out

- **Two images (pyramid at 10, history at 11).** Every pipeline with set 0 counts the layout. Refracting water would
  reach 17 sampled images, past MoltenVK's and the Android baseline's 16.
- **The trace inline in `shadeLightsPbr`** (the first version in this PR). It used the normal-mapped normal and the
  material's roughness, but cost 5.5–7.5 ms with a glossy floor on 45 % of the screen against a 1.0 ms target, and
  0.3 ms with SSR off from being compiled in.
- **Raising the march distance alone.** It costs linearly in steps, misses thin objects with long steps, and does
  nothing for `facing`, which was the limit at 48°.
- **Planar reflections for the sea.** They are exact, but cost a second scene pass and suit only one flat plane. #258's
  ocean mode may still add them.
- **A normal-roughness prepass output for the half-resolution pass** (Godot's Forward+ way). Every prepass pipeline
  would change. The trace rebuilds the normal from depth instead; normal maps then do not bend the reflection, and
  the lit shader still applies the material's roughness.
- **A fixed start offset** for opaque self-hits. It still hit the surface in the next cell at grazing angles, which
  showed as a hatch.
- **Renaming the tier to `rendering.ssr`.** That needs a project-file migration for no behaviour change.

## Consequences

- Water reflects the shore at strategy distances and steep pitches. Goldens with refracting water and SSR changed once:
  `water-fall`, on both drivers.
- Opaque SSR costs nothing until a world enables it. Enabling it turns the prepass on, adds the chain passes and the
  half-resolution trace, and holds a frame-old colour. Reflections are half-resolution and ignore normal maps. Moving objects' reflections trail by a frame. The grid and Spine
  are not in the prepass, so opaque SSR does not find them.
- Cost on the M5 at 3024 × 1898, a glossy floor on 45 % of the screen: water's Hi-Z trace is within noise of `Off`;
  the chain passes are 0.29–0.34 ms; the half-resolution trace is 1.55 ms (`Low`) to 1.85 ms (`High`), against the
  proposal's 1.0 ms target (the inline trace was 5.5–7.5 ms). All of opaque SSR adds 0.2–0.25 ms over SSR off, since
  the prepass it turns on saves the scene pass about 2 ms here (re-measured after merging ADRs 0297, 0298 and 0301). Compiled into `Mesh.vk.frag`, the upsample costs nothing
  measurable with SSR off (the inline trace cost 0.3 ms).
- With `Low`, long grazing rays near the camera can exhaust the 32 iterations and keep the fallback reflection.
- Spatial surface shaders gain the trace: every committed surface shader was rebuilt. Games rebuild theirs on the
  engine bump (the build does it).
