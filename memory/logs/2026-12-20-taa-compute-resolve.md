---
summary: >-
  The base TAA cost (about 1.6 ms at 2560 x 1440 on the M5) was looked at. A compute resolve with groupshared tiles,
  the way Unreal's TAA and FSR 2 do it, matched the image but saved only about 0.1 ms (0.5 ms at 2x history): the tile
  load and storage writes cost almost what the shared reads saved. Reverted; the proposal is dropped with its numbers.
  TAA's GPU zone now splits into translucent depth, resolve and copy. The 2x history costs 1.6 -> 6.6 ms, not 15.3.
---

# 2026-12-20: TAA resolve in compute (dropped)

Branch `fix/taa-cost`, stacked on `feature/taa-history-2x` (ADR 0304). Proposal
`docs/design/future/taa-compute-resolve.md` (dropped).

## What was measured

- The first reading (TAA 4.5 ms at 1440p, 15.3 ms with the 2x history) was a noisy run. Alternating runs on a quiet
  machine give 1.55–1.75 ms, and 6.6 ms with the 2x history. Other GPU work (a game running) doubles every pass:
  check the tonemap zone (about 0.1 ms when quiet) before trusting a run.
- New GPU sub-zones inside `taa`: `taa translucent depth` (0.02 ms), `taa resolve` (about 1.5 ms), `taa copy`
  (0.11 ms). Under MoltenVK the sub-zones around a compute dispatch were misattributed (0.00 ms at 2x); the whole `taa`
  zone was right.
- Fragment resolve, stubbed: centre-only neighbourhood 0.70 ms, no per-sample maths 1.34 ms; disocclusion, moments,
  wide filter, bilinear history, depth loads each 0.1–0.2 ms, within noise.

## Dead end: compute resolve with groupshared tiles

Built and reverted. Phase 1 of the proposal: `Taa.vk.comp.slang`, 8 × 8 groups loading a 10 × 10 tile of weighted
colour and depth, storage-image history targets (`PostTargetDesc.Storage`), the dispatch with its barriers. The TAA and
TAAU render tests passed unchanged.

| | Fragment | Compute |
|---|---|---|
| 1× history | 1.55–1.75 ms | 1.41–1.71 ms |
| 2× history | 6.63 ms | 6.13 ms |

The compute resolve's cost: dispatch and storage writes 0.23 ms, tile load 0.21, neighbourhood 0.38 (0.86 in the
fragment shader), history path about 0.6. The shared reads saved about 0.5 ms and the compute pass's own work cost
about 0.4. Don't redo this on Apple GPUs without one of: half-precision maths, an R11G11B10 history, or a cheaper
neighbourhood.

## Corrected

- The 2x history's cost in ADR 0304, its plan, `post-processing.md` and the 2026-12-19 log: 1.6 → 6.6 ms at 1440p
  (about four times), not 4.5 → 15.3.

## State changes

None.
