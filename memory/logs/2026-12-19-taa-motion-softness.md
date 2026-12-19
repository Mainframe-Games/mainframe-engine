---
summary: >-
  The faint trail the owner saw on every object while the Demo's camera orbited was resampling blur. Each history fetch
  between texels blurs it, and under slow motion (a third of a pixel a frame) the blur built up over the history's
  frames. TAA now lowers the feedback where the fetch falls between texels (ResampleCut 0.3) and fetches with a sharper
  cubic (C 0.75). Moving edges went from 2.2x to 1.6x the still camera's error against a supersampled frame.
---

# 2026-12-19: TAA stays sharper under slow motion

Branch `fix/taa-motion-softness`, stacked on `fix/taa-glass-depth-velocity` (#293). Small fix, no plan.

## How it was found

- I researched first, as the owner asks for engine bugs (Unreal's TAA and TSR, Karis, Hoppe et al.). Unreal treats the
  history weight during motion as a trade between stability and sharpness. Unreal's TAA moves weight to the current
  frame as pixels move faster, and TSR keeps a higher-resolution history.
- No lag. A host scene with a panning camera put TAA edges within 0.004 px of the no-AA edges. The Demo capsule's
  0.73 px edge offset stayed the same at feedback 0.8, so it is a static bias, not a trail.
- Softness. A new host scene, `taa-edges-drift` (the edges scene, camera drifting 0.006 m a frame), scored against a
  4x supersampled frame:
  - moving 2.54, still 1.14, no AA 3.6;
  - the moving error grows with feedback: 2.06 at 0.8, 2.54 at 0.94, 2.91 at 0.97.
  - Each history resample blurs it, and the blur accumulates.

## Variants (moving error; still error 1.138 in every row)

| Variant | Moving error | Motion flicker |
|---|---|---|
| main | 2.54 | 2.89 |
| MovingPixels 1 | 2.38 | 2.76 |
| feedback cut by resample offset, k 0.15 | 2.06 | 2.52 |
| k 0.3 | 1.93 | 2.42 |
| k 0.5 | 2.01 | — |
| cubic C 0.75 | 2.44 | 2.85 |
| cubic C 1.0 | 3.03 | — |
| **k 0.3 + C 0.75 (shipped)** | **1.84** | **2.33** |

No AA's motion flicker is 4.38.

## Measured

- Demo orbit, frames 440–451:
  - Error against no AA on edges: 9.54 → 7.73.
  - 2–3 px from edges: 0.89 → 0.60.
  - Far from edges: 0.45 → 0.28.
  - The #293 glass edge: 5.41 → 4.23.
- Goldens re-recorded (all wind or motion; inspected, sharper, no artifacts): `taa-foliage`, `forest-mini`, `spatial-shaders-taa`, `tree-forest-g8e`. `taa-foliage` was the one scored: against the 4x supersampled frame it went 3.39 → 2.70 (no AA 3.97).
  its leaves are less smeared.
- New render test `ASlowlyMovingCameraStaysSharp`: moving error under 2x still (main 2.2x, now 1.6x).

## Left

- A higher-resolution history, as in Unreal's TSR and `r.TemporalAA.HistoryScreenPercentage`, is the larger step if
  motion sharpness matters more.
- The lavapipe goldens for these four come from this branch's CI run (`just goldens-from-ci`).

## Follow-up: supersampled history (ADR 0304, opt-in)

The owner asked for the root cause. Unreal keeps a higher-resolution history (`r.TemporalAA.HistoryScreenPercentage`).
I built it: `rendering.taaSupersampledHistory`, the history at 2× (plan `2026-12-19-taa-supersampled-history`).

- Sharpness:
  - Moving edges are 1.2× the still error (1.6× at 1×).
  - Demo orbit, band 2–3 px from edges: 0.60 → 0.36.
  - The #293 glass edge: 4.23 → 3.20.
- One fix was needed. The disocclusion search steps 2 texels: at 1 texel a glass pane's edge flickered (70 against
  18 pixels).
- Cost on the M5 (Demo, GPU `taa` zone): 0.48 → 1.66 ms at 1280 × 720, and 1.6 → 6.6 ms at 2560 × 1440 (first read
  as 4.5 → 15.3 ms, a noisy run; re-measured in `2026-12-20-taa-compute-resolve`). The owner made it opt-in, and the
  base TAA cost is next.
- `JobSchedulerTests.TheFirstBlockedEntryToTheLockAllocatesNothing` failed once in a full `just test` run and passed
  3/3 alone: flaky under load (not this change).

## State changes

None.
