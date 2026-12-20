---
summary: >-
  Issue #297: Volumetric clouds had stepped, blocky edges that never settled. The temporal pass averaged each quarter-res
  texel's whole footprint and the composite upsampled that 4 ×, which drew the march's texel grid at every edge; the
  height profile also turned every cloud core into a flat-topped column. The temporal pass now reconstructs a half-res
  history from the jittered samples at their footprint points, and the profile is a dome.
---

# 2026-12-20: Volumetric clouds lose their blocky edges

Branch `fix/cloud-blocky-edges`. Small fix, no plan.

## Cause

Reproduced with the issue's sky (coverage 0.4, base 1900 m, thickness 700 m, scale 900 m, camera 150 m up, TAAU 0.75):
new `clouds` variant 20. Experiments, each a host capture:

- At 2 × the window size the blocks kept their size in pixels; with the march at full resolution (`PostTargetScale.Full`,
  `Scale` 1, a throwaway edit) they were gone. So the blocks are the march's ¼-res grid, as the issue guessed.
- The upsample was already depth-aware bilinear; the grid came from the temporal pass, which averaged each texel's 4 × 4
  footprint (right for far clouds) so the composite's bilinear 4 × upsample of opaque-against-sky showed the texels.
- At full resolution the clouds still had flat lids at the layer's top: `saturate(4 (d − 0.9 h))` on the Layer tier's
  density `d`, which saturates a quarter of the way into the noise's range.

## What changed

- `VolumetricCloudsTemporal` runs at ½ res (`HistoryDesc` `Half`, `HistoryScale` 2, its own `TemporalPush` with the
  noise frame and the march's size): each history texel gathers the 2 × 2 nearest march samples weighted by a Gaussian
  (σ 0.75 history texels) of the distance from their footprint points (`cloudSubTexel`, now in
  `include/cloud_samples.slang` and shared with the march) to its centre, skipping depth mismatches; blend 0.05 × the
  gather's weight. All-empty neighbourhoods return empty before any depth read (exact: the clip box would force it).
  Unreal's volumetric render target reconstructs at ½ from a ¼ trace the same way; Horizon Zero Dawn's clouds update a
  fraction of pixels per frame into a full-res history.
- The composite upsamples the ½-res history 2 ×.
- The march's profile is a dome: signal `(n − t) / max(1 − t, edge)`, cloud where it exceeds h², tops at √signal.
- Render test `TheMarchGridDoesNotShow`: second differences of luminance by pixel phase mod 4 in variant 20 without TAA
  at 640 × 360; the share on a 4 × upsample's bend phases was 0.44 before, 0.002 after (limit 0.1).
- Cost: "volumetric clouds" 0.68–0.80 ms before, 0.83–0.95 ms after at 1920 × 1080 (shared GPU); a 3 × 3 gather was
  0.90–1.06 ms, so the gather reads only the 2 × 2 texels on the history texel's side.
- The moltenvk goldens for the Volumetric noon, sunset and night shots, re-recorded and inspected: edges rounded.

## Dead ends

- A domain warp of the field lookup by the detail volume (±⅛ of the scale, two decorrelated channels) to break the value
  noise's axis-aligned contours: no visible change at ¼ res, a 3D tap per step. Removed.
- Erosion off: no change in the steps. The residual small steps along diagonal gaps are the field's value-noise lattice
  (they show at full resolution too), now a known issue in `docs/design/clouds.md`.

## Not done

- The lavapipe goldens for the three Volumetric shots: removed here (they show the old edges); CI records the new frames
  without a golden, then `just goldens-from-ci <run-id>` (phase 2).
- σ was not tuned: 0.5 would be sharper and noisier.

## State changes

None.
