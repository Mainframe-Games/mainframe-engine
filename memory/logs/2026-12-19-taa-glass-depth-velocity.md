---
summary: >-
  #293, the shake on the Demo's checker pillar: the glass block on the banner, whose edge lines up with the pillar's
  side, flickered under TAA because #295's presence mark turned #292's temporal moments off under glass. Glass now
  writes its own depth and motion vectors just before TAA resolves (Unreal's "Output Depth and Velocity", ADR 0305,
  StandardMaterial3D.OutputDepthAndVelocity, on by default), so it needs no mark. Demo glass edge 49 → 5.4.
---

# 2026-12-19: Glass writes its own depth and motion vectors before TAA

Branch `fix/taa-glass-depth-velocity`. Plan: `memory/plans/2026-12-19-taa-glass-depth-velocity.md`. ADR 0305.

## How it was found

- The owner saw the shake on a 1× 60 Hz monitor (XB271HU), maximized or fullscreen, and not on the 2× Retina display at
  60 or 120 Hz. Frame pacing was steady: a median of 16.7 ms in Release and in Debug.
- Fixed-fps Demo captures are deterministic, and the shake is in the frames. The method:
  `--scene Assets/Scenes/basic_3d.mfscene --fixed-fps 60 --max-frames N --screenshot f.png --hidden`, 1280 × 720,
  frames 440–451.
- The metric is frame-to-frame change on the ~90 pixels of the glass block's edge (x 630–720, y 245–305 at 720p).
  Second differences and streak energy over the whole frame misled.
- Results on that edge:
  - Without anti-aliasing: 0.34.
  - main: 49.2.
  - Disocclusion off, centre velocity, feedback 0.95/0.98, no temporal spread, min/max box, or no WarmSpot shadows:
    46–50 each.
  - Glass drawn with plain alpha (no mark): 6.0. Moments kept under glass but not water: 6.1. Both brought back a
    moving pane's trail (`AMovingPaneOfGlassLeavesNoTrail`: 656 pixels).
- Web research matched three leads, none of which fit:
  - An M5 frame-pacing report on external displays. Unverified, and the frames themselves show the shake.
  - TAA sub-pixel wobble.
  - Panel overdrive. The owner ruled this out: other games look fine on the monitor.
- Engines solve this by having translucent surfaces write velocity (Unreal), with FSR 2's transparency mask as the
  softer variant.

## What changed

- `StandardMaterial3D.OutputDepthAndVelocity` (default on). `MaterialRenderState.OutputsDepthAndVelocity` is true for
  blended, depth-tested surfaces only. The new key field `PipelineKey.DepthAndVelocity` makes such glass blend with
  `Alpha` instead of `AlphaMarked`.
- `ScenePrepass.TranslucentPass`: velocity and depth loaded, compatible with the prepass. Its barriers are shared with `End`.
- `MeshRenderer.DrawTranslucentDepthAndVelocity`: the prepass loop over the transparent list
  (`MaterialGpu.TranslucentPrepassable`). Previous model matrices now cover the transparent instances too.
- TAA calls `PostEffectContext.RecordTranslucentDepthAndVelocity`, which goes through
  `IPostOutput.RecordTranslucentDepthAndVelocity`. That uses `IPostProcessHost.TranslucentDraws`, which the render
  server implements. Sub-viewports do nothing.
- Render test `TaaTests.GlassUnderAStillCameraDoesNotFlicker` (host scene `taa-flicker-glass`): 712 flickering pixels on
  main against a limit of 76, 18 now.
- Unit test `GlassOutputsItsDepthAndVelocityByDefault`.

## Measured

- Demo glass edge: 5.41 (main 49.2, no AA 0.34). Whole frame, pixels changing by 20 or more per frame: 2832
  (main 2992, no AA 2022).
- All 9 TaaTests pass. That includes the moving pane's trail.

## Dead ends

- The first test scene, a tilted pane over a plain wall with a drifting camera, did not reproduce the shake.
  It needs detail behind the glass that aliases with the jitter: the checker pillar in the Demo, the strips in the test.
- Flagging glass moments as usable only near glass (x13) failed at 45.9, because the gate kept them out. Removing the
  gate cut the shake (7.8) but reopened the trail risk.

## Follow-up: glass edges in CI (lavapipe)

`GlassUnderAStillCameraDoesNotFlicker` failed on lavapipe: 26 pixels against a limit of 19. MoltenVK had the same
18 pixels (worst 199 of 255) but renders the test at 320 × 240, so its limit is 76. The pixels were the strips just
outside the pane's edges. Their 3 × 3's closest depth switches between glass and strip with the jitter, the history
texel stored the other one on alternate frames, and the temporal moments were dropped, so the coherent aliasing
flickered. Variants:

- Trust the moments wherever the disocclusion test keeps the history: 4 pixels, but the moving box's trail came
  back (`AMovingObjectLeavesNoTrail`).
- Trust them when the stored depth matches a surface in the current 3 × 3: 15 pixels.
- In a 5 × 5: 4 pixels, but the 2× history lost sharpness under motion (1.58 against 1.52).
- The 5 × 5 match for still pixels only (under 0.01 px of motion): 4 pixels, worst 54, every MoltenVK TAA test and
  golden unchanged. On lavapipe the TAAU box left a trail (76 pixels): a still background pixel beside the moving box
  trusted the box's moments.
- **Shipped:** the 5 × 5 match only where nothing in the 5 × 5 moves: 4 pixels, worst 54.

## State changes

None.
