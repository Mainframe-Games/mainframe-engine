---
summary: >-
  The Demo's Basic 3D scene shimmered under TAA: an edge-on checkered box top swung by up to 195/255 between frames
  under a still camera, and glass shimmered while orbiting. TAA's spatial variance clip clipped converged history to
  whichever colour the jitter showed in the whole 3 x 3. The clip box now also spans the reconstruction's temporal
  moments, kept in a second history attachment.
---

# 2026-12-16: TAA holds still on coherently aliased thin detail

Branch `fix/taa-flicker`. Medium fix in an existing design (ADR 0166's resolve), no separate plan: the diagnosis is
below and the shipped design is in `docs/design/post-processing.md#taa`.

## What changed

- `Post/Taa.vk.frag.slang`: a second output (MRT) holds an exponential mean (YCoCg, Karis-weighted space) and variance
  of the reconstructed colour, reprojected like the colour (`kMomentFeedback` 0.5). The clip box is widened to the
  temporal mean +- `kTemporalSpread` (0.75) sigma, only where the history texel at the reprojected spot saw this pixel's
  depth; elsewhere the moments start again.
- `PostTargetDesc.SecondFormat`: a pooled target or history pair can carry a second colour attachment (both pools'
  creators use `Attachments()`). `TaaEffect.HistoryDesc` uses it; binding 4 reads last frame's moments.
- Render test `TaaTests.AStillCameraDoesNotFlicker` with the host scene `taa-flicker` (thin cream/navy strips at a
  grazing angle, still camera): 2590 of 76800 pixels changed by more than 24 between frames before (worst 122), 0 now
  (worst 20).

## Measured

- Demo, still camera at 2560 x 1316, pixels changing by more than 20 between frames: 240 deg 145 -> 3, 150 deg 91 -> 1,
  20 deg 7 -> 1. Orbiting, second temporal difference > 30: glass sphere 1070 -> 271, banner 188 -> 58, model
  1414 -> 668.
- Against the 4x supersampled frames: taa-edges 33.14 -> 33.16 dB (error 1.192 -> 1.183), TAAU 29.95 dB unchanged;
  taa-foliage 28.86 -> 28.45 dB (error 3.133 -> 3.400, limit 3.53), TAAU foliage 27.26 -> 27.01 dB.
- Spread 1.0 flickered less (worst 16) but cost foliage 0.58 dB; 0.5 left 295 flickering pixels. Fading the spread
  with screen speed did not help foliage (its leaves move slowly).

## Decided

- The TAA history doubles (two RGBA16F attachments per target: 66 MB at 1920 x 1080, 118 MB at 2560 x 1440). The owner
  accepted that cost; an RG16F luma-only variant would halve the addition but cannot widen the chroma axes.

## Learned

- The disocclusion test passes and the clip alone causes it: with the clip removed the worst change fell from 195 to 18.
  An edge-on face packs several texels into 2-3 px, and the jitter flips the whole strip at once, so no spatial
  neighbourhood (3 x 3 or wider) holds both colours on some frames.
- Not the cause: shadows and lights (each turned off), mipmaps (an 8 x 8 checker with 2 x 2-texel checks has the same
  pattern at mip 1 under nearest), the glass's blending (marking blended surfaces reactive changed 3%), the texture
  cache.
- The moments must be gated by the history's centre texel depth, not the 3 x 3 disocclusion test: with the 3 x 3 alone
  the moving box in taa-ghost left a red trail.

## Still open

- Foliage in the wind is 0.41 dB further from the supersampled frame.
- Not checked by eye in the live Demo window.

## State changes

None.
