# Plan: Glass outputs depth and velocity for TAA (issue #293)

**Status:** in progress
**Docs:** [post-processing.md — depth prepass, motion vectors, glass](../../docs/design/post-processing.md#taa),
[materials-and-meshes.md](../../docs/design/materials-and-meshes.md); issue #293; PRs #292 (temporal moments), #295
(the glass presence mark)
**Started:** 2026-12-19

## Goal

Under TAA, the edges of blended surfaces (glass) hold still while the camera moves, as they do without anti-aliasing,
and a pane of glass that moves still leaves no trail. The Demo's Basic 3D banner glass over the checker pillar no
longer shakes on a 1× display.

Diagnosis (2026-12-19, Demo frames 440–451, 1280×720, fixed 60 fps): the shaking pixels are the glass block's
silhouette, where each jittered frame shows glass (~170) or background (~33). The 90 edge pixels jump by 49 levels a
frame on main against 0.3 with no AA. Glass writes no depth or motion vectors, so #295 marks it and turns #292's
temporal moments off there to stop a moving pane's trail; the moments are what hold jittering edges still. With the
moments on for glass the edge drops to 6, but a moving pane's trail comes back (656 px in `taa-ghost-glass`).

The Unreal approach ("Output Depth and Velocity" on translucent materials): glass writes its own depth and motion
vectors into the buffers TAA reads. Then TAA reprojects glass with its own motion, the history's same-surface depth test
rejects a pane's trail, and glass edges keep their moments.

## Not in scope

- Water, waterfalls and spray: they keep `AlphaReactive` (their flow animates under static motion vectors).
- Particles, Spine, the grid, Label3D and UI panels: still the velocity of what is behind them.
- Sub-viewports (no TAA history).
- Glass in the depth the effects before TAA read (clouds, fog, SSR, depth of field): they keep seeing what is behind.

## Steps

- [x] Regression test first: ~~host scene `taa-glass-edge` (a half-transparent pane over a dark wall, camera orbiting
  sub-pixel per frame) and `TaaTests.AGlassEdgeHoldsStill`~~ (did not reproduce on main: no detail behind the glass;
  replaced by `taa-flicker-glass` and `GlassUnderAStillCameraDoesNotFlicker`, 712 flickering pixels on main, limit 76): the pane's edge pixels change between frames about as much
  as without anti-aliasing. Verified by: it fails on main.
- [x] `StandardMaterial3D.OutputDepthAndVelocity` (blended materials; default on, saved only when off), in the
  material's render state. Verified by: unit test for the default, the round trip and the pipeline key.
- [x] A glass depth-and-velocity pass in the post chain, right before `Taa` (after volumetric clouds and fog, SSR's
  history and depth of field): the main view's blended surfaces with the flag, drawn with the prepass's depth and
  velocity shaders into the scene depth and velocity, depth GREATER with writes, where the surface's alpha is above 0.
  Verified by: the velocity debug view shows the Demo's glass with the pillar's motion; validation gate, allocation gate.
- [x] TAA: blended surfaces that output depth are no longer presence-marked; glass without the flag keeps the mark.
  Verified by: `AMovingPaneOfGlassLeavesNoTrail` and `AGlassEdgeHoldsStill` pass.
- [x] Measure the Demo glass edge (90 pixels, frames 440–451) against main (49) and no AA (0.3), and the glass trail.
  Verified by: numbers in the log.
- [x] Docs: post-processing.md (motion vectors, glass), materials-and-meshes.md (the flag), the log; ADR for the flag.
  Verified by: `just workflow-check`.
- [x] Gates: `just build`, the Release build, `just test`, `just test-render`, `just format-check`, `just
  shaders-check`, `just workflow-check`.

## Done when

- `AGlassEdgeHoldsStill` fails on main and passes on the branch.
- `AMovingPaneOfGlassLeavesNoTrail` passes.
- The Demo glass-edge metric is at most 10 (main: 49).
- Every gate passes, and no golden changes other than ones whose PNGs were inspected and named in the PR.
- The owner sees no shake on the pillar on the XB271HU.

## Open questions

- Light shafts run after TAA and read the scene depth: with glass written there, glass occludes the sun's shafts.
  Decided 2026-12-19 (owner): accept.
- Should the flag default to on (glass fixed everywhere) or off (opt in, as in Unreal)? Decided 2026-12-19 (owner): on.
