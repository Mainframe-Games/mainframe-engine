---
summary: >-
  The colour-correction LUT can apply before the tonemap on ACEScct scene colour (#307, for solarpunk-colonysim#34):
  PostProcessProfile.AdjustmentColorCorrectionSpace = LutSpace.SceneLog. TonemapPost converts to AP1/ACEScct, looks up
  with exact trilinear, blends by the strength and converts back before the curve. ADR 0312.
---

# 2026-12-21: a scene-log colour-grading LUT before the tonemap

Branch `claude/keen-ellis-06151e`. Small-to-medium work, [ADR 0312](../decisions/0312-scene-log-lut-in-acescct.md).

## What changed

- `LutSpace` (`Display`, `SceneLog`) and `PostProcessSettings.AdjustmentColorCorrectionSpace` (exported on the profile,
  in `MovedPropertyNames`); `LutEnabled`, `DisplayLutEnabled`, `SceneLogLutEnabled`; `ColorGradeEnabled` no longer counts
  a scene-log LUT.
- `TonemapPost.vk.frag`: set 2 = the LUT, `gradeSceneLog` (Rec.709 → AP1 → ACEScct, eight-`Load` trilinear, blend,
  back) before the curve; push block + `lutStrength`, `lutMax`. Main view (`VulkanRenderer.Presentation`) and
  `PostTonemapPass` (sub-viewports) bind it.
- `Post/LutSets.cs`: the LUT descriptor ring, moved out of `ColorGradeEffect` and shared.
- `ColorSpace.LinearToAcesCct`/`AcesCctToLinear` (float: the curve; `Vector3`: with the primaries), `Rec709ToAp1`,
  `Ap1ToRec709`.
- Tests: unit `AcesCctMatchesTheSpecAndRoundTrips`, `TheLutSpaceDecidesWhichPassAppliesTheLut`,
  `TheProfileExportsTheLutSpace`, the enable rules and round trip; render `post-grade --count 5|6|7`
  (`ASceneLogIdentityLutLeavesTheImageUnchanged`, `ASceneLogLutGradesSceneColourInAcesCct`: math checks, no golden).

## Why this way

- ACEScct rather than Unreal's log2 shaper: grading tools export it. Details in ADR 0312.
- The first render run failed: pure green's red read 5 through an identity scene-log LUT. Hardware trilinear weights
  (8-bit on Apple GPUs) plus AP1 → Rec.709 cancellation and the sRGB toe. Fixed by interpolating in the shader.
- The property is `AdjustmentColorCorrectionSpace` rather than the issue's bare `LutSpace`, to sit with the other
  `AdjustmentColorCorrection…` settings; the enum is `LutSpace`.

## State changes

None.
