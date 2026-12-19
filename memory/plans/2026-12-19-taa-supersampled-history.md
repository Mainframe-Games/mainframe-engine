# Plan: TAA keeps its history at twice the output resolution

**Status:** done
**Docs:** [post-processing.md — TAA](../../docs/design/post-processing.md#taa); log
[2026-12-19-taa-motion-softness](../logs/2026-12-19-taa-motion-softness.md); PR for `fix/taa-motion-softness`
**Started:** 2026-12-19

## Goal

The faint trail the owner still sees behind everything while the camera moves (after `fix/taa-motion-softness`) goes,
at its root. TAA resamples its history every frame, and each resample between texels blurs it. Unreal's answer is a
history at a higher resolution than the screen (`r.TemporalAA.HistoryScreenPercentage` up to 200, TSR's
`r.TSR.History.ScreenPercentage`): the blur of resampling is then a quarter of a screen pixel's. The owner chose it on by
default (2026-12-19), at four times the history's memory (about 470 MB at 2560 × 1440, 1 GB at 3840 × 2160).
Measured, it made TAA's GPU time about four times longer (1.6 → 6.6 ms at 2560 × 1440 on the M5), and the owner made it opt-in (ADR
0304); the base TAA cost is the next work.

Prototype (2026-12-19), `taa-edges-drift` against the 4× supersampled frame:

- moving error: 1.84 with the committed fix (2.54 before it), 1.31 at 2×;
- still error: 1.14 → 1.17;
- `taa-flicker` unchanged;
- `taa-flicker-glass` 18 → 20 pixels, once the disocclusion search covers the same screen area as at 1×. Without that
  change it was 70: its 3 × 3 history texels shrank to 1.5 screen pixels.

## Design

- `PostTargetScale.Double`: the TAA history pair (colour + temporal moments) at twice the output on each side.
- The resolve treats the history's size as its output size. Unlike TAAU it keeps the variance box and absolute weights
  (the input is not sparse). Its reconstruction is `UpscaleFilterFalloff(2)`, 0.4 history pixels; 1.5 history pixels
  measured softer (1.5 moving).
- The disocclusion search steps by the history scale (flag 8), so it covers the same 3 × 3 screen pixels as before.
- `SceneColorCopy` samples bilinearly at the target pixel's centre: a same-size source copies exact texels, and a 2×
  source averages each 2 × 2 block.
- 8 jitter samples, as now. A 32-sample cycle measured sharper when still (0.96) but flickered (181 pixels in
  `taa-flicker`, limit 76).
- Keep `ResampleCut` and `HistorySharpness`. Both still help at 2× (1.31 against 1.46–1.59 without them).
- `rendering.taaSupersampledHistory` (bool, default false after measuring) → `EngineOptions` / `IVulkanContext.TaaSupersampledHistory`.
  It is read when TAA creates its resources (the first TAA frame). shortcut: no live switch; add one through a
  device-idle rebuild like the render scale if a settings menu needs it.
- TAAU and sub-viewports: the history is twice their output too (one rule); TAAU narrows the reconstruction with the full ratio.

## Not in scope

- A history above 2×, or a fractional scale (Unreal allows 100–200 %).

## Steps

- [x] Regression test: `ASlowlyMovingCameraStaysSharp` also runs with `--taa-supersampled` and holds that run to 1.3×
  the still error (the 1× run keeps 2×). Verified by: 1.6× at 1× fails 1.3×; the 2× run passes (1.2×).
- [x] The history at 2×, flag 8 in the resolve, the averaging copy, the setting through `ProjectSettings` →
  `EngineOptions` → `VulkanRendererOptions` → `IVulkanContext`. Verified by: a unit test for the
  default and the round trip; `TaaTests` render tests pass.
- [x] Measure: the Demo orbit (edge bands against no AA, the #293 glass edge), the GPU time of the resolve and the copy
  at 1280 × 720 (profiler), the history's memory. Verified by: numbers in the log.
- [x] Docs: post-processing.md (TAA history, the setting), project-and-gamehost.md (the setting), the log; ADR for the
  default and its memory. Verified by: `just workflow-check`.
- [x] Gates: `just build`, the Release build, `just test`, `just test-render` (goldens inspected), `just format-check`,
  `just shaders-check`, `just workflow-check`.

## Done when

- Under a slowly moving camera, TAA is at most 1.3× its still error against the supersampled frame (now 1.6×).
- No TAA flicker test gets worse by more than a few pixels.
- Every gate passes; changed goldens inspected and named in the PR.
- ~~The owner sees no trail while orbiting in the Demo on the XB271HU.~~ Opt-in after measuring the cost; the owner tries
  it with `"taaSupersampledHistory": true` in the Demo's `project.mfproj`.
