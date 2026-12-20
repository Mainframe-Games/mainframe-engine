---
summary: >-
  Depth of field gained a tilt-shift mode (#306, for solarpunk-colonysim#33): CameraAttributesPractical.DofMode =
  TiltShift blurs the top and bottom of the image around a horizontal band of focus (DofTiltBandCentre,
  DofTiltBandHeight, DofTiltFalloff), whatever the depth. Same three DoF passes; only the circle of confusion changes.
---

# 2026-12-20: a tilt-shift depth-of-field mode

Branch `feature/tilt-shift-dof`. Medium work, [plan](../plans/2026-12-20-tilt-shift-dof.md).

## What changed

- `DepthOfFieldMode` (`Distance`, the default; `TiltShift`) and `DofTiltBandCentre` (0.5), `DofTiltBandHeight` (0.3),
  `DofTiltFalloff` (0.2) on `PostProcessSettings` and `CameraAttributesPractical`; `DofEnabled` is true in tilt-shift
  with a non-zero amount, without a plane; CPU mirror `PostProcessSettings.DofTiltBlur(y)`.
- `include/dof.slang`: `circleOfConfusion(depth, y)`; flag 4 takes the blur from the pixel's height on screen. The push
  block grew to 64 bytes (`DofPush`).
- Tests: unit `TiltShiftBlursAboveAndBelowTheBandWhateverThePlanes`; render `post-dof --count 4`,
  `TiltShiftBlursTheTopAndBottomButNotTheBand` (math checks against the frame without DoF, no golden).

## Why this way

- Neither Godot nor Unreal has a tilt-shift setting: both leave it to a post material that blurs by screen height.
  The band in the existing DoF is that, with the bokeh gather and its quality setting for free.
- Both sides of the band get a positive (background) circle: the gather limits a blurrier tap behind a sharper texel,
  so the band's edges stay crisp instead of the foreground rows spreading over it.
- A focal plane tilted with the camera, the issue's alternative, is not built (not needed by the game yet).
- The settings are named `DofTilt…` rather than the issue's bare `Tilt…`, to group with the other `Dof…` settings.

## State changes

None.
