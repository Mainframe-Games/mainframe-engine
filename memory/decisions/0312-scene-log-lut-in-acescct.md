# ADR 0312 — A scene-log colour-grading LUT before the tonemap, in ACEScct

- **Date:** 2026-12-21
- **Status:** accepted
- **Docs:** docs/rendering/color-pipeline.md (Colour-grading LUTs), docs/rendering/post-processing.md (The profile); issue #307

## Context

#307 (solarpunk-colonysim#34): the `AdjustmentColorCorrection` LUT (ADR 0168) applies after the tonemap, on
display-encoded values. It cannot grade scene-referred colour: highlights the tonemap clipped cannot come back, and a
grade looks different at each exposure. The game asked for an option to apply the LUT before the tonemap on
log-encoded scene colour, with a stated shaper.

Unreal grades in log space before its film curve: its combined LUT is indexed by a pure log2 shaper (14 stops around
0.18 grey). Film and grading applications use ACEScct (Academy S-2016-001) on ACES AP1 primaries.

## Decision

- **`PostProcessSettings.AdjustmentColorCorrectionSpace`** (`LutSpace.Display`, the default, or `SceneLog`), exported on
  `PostProcessProfile` with the other adjustments. The same `AdjustmentColorCorrection` texture and strength serve both;
  `AdjustmentEnabled` gates both. Brightness, contrast and saturation stay display adjustments after the tonemap.
- **The shaper is ACEScct on AP1**: linear Rec.709 → AP1 (Bradford to the ACES white) → ACEScct per channel → the LUT →
  back. ACEScct's 0–1 covers about −0.0069 to 222.9 linear; brighter values clamp to the cube's top face. Chosen over
  Unreal's log2 shaper because Resolve and other grading tools export ACEScct-to-ACEScct `.cube`s, so a grade made there
  applies as made; no tool writes Unreal's. `ColorSpace.LinearToAcesCct`/`AcesCctToLinear` mirror it for code-built LUTs
  and tests.
- **Where:** in `TonemapPost`, after exposure, light shafts and (non-soft-light) glow, before the curve, so a grade does
  not shift with exposure and sees everything the curve will compress. The strength blends in ACEScct. The LUT binds at
  the post tonemap's set 2 (main view and `SubViewportPost`), through `LutSets`, the descriptor ring the colour grade's
  set 1 already used (moved out of `ColorGradeEffect`).
- **Full-precision trilinear in the shader** (eight `Load`s) instead of the sampler's filtering. GPUs may filter with
  8-bit weights; AP1 → Rec.709's cancellation turned that error into up to 5 sRGB codes on a saturated colour's
  near-zero channel (pure green through an identity LUT). With exact weights an identity scene-log LUT reproduces the
  colour chart within ±1.

## Consequences

- A world with a scene-log LUT runs the post tonemap (non-default settings) and no LUT lookup in the colour grade; the
  grade runs only if something else asks for it.
- The LUT texture stays `R16G16B16A16_SFLOAT`: half floats keep ACEScct to about ±0.002 stops, which through the same
  cancellation can still move a saturated colour's near-zero channel by a code or two. Not worth a 32-bit format.
- Highlights above ~223 linear (after exposure) are graded as the cube's top face.
- Not built: Unreal's log2 shaper as a second option, a LUT per camera, a 1D shaper LUT.
