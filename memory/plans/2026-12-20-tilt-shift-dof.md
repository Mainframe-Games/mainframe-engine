# Plan: a tilt-shift depth-of-field mode (#306)

**Status:** done
**Docs:** [Colour pipeline](../../docs/rendering/color-pipeline.md) (the depth-of-field row),
[Post-processing](../../docs/rendering/post-processing.md), [ADR 0168](../decisions/0168-cinematic-post-chain.md)
**Started:** 2026-12-20

## Goal

`CameraAttributesPractical.DofMode = DepthOfFieldMode.TiltShift` blurs the top and bottom of the image around a
horizontal band of focus (`DofTiltBandCentre`, `DofTiltBandHeight`, `DofTiltFalloff`), whatever the depth, so a city
reads as a miniature (solarpunk-colonysim#33).

## Not in scope

- A focal plane tilted with the camera (the issue's alternative): the screen band is the smallest hook and what city
  builders use; a tilted plane can follow if a game asks.
- A new effect or pass: the mode reuses `DepthOfFieldEffect`'s three passes; only the circle of confusion changes.

## Steps

- [x] 1. `DepthOfFieldMode` (`Distance`, `TiltShift`) and the three band settings on `PostProcessSettings` and
  `CameraAttributesPractical` (`ApplyTo`); `DofEnabled` true in tilt-shift with a non-zero amount; CPU mirror
  `PostProcessSettings.DofTiltBlur(y)`. Verified by: `CinematicPostTests` unit tests (defaults, the ramp).
- [x] 2. `include/dof.slang`: `circleOfConfusion(depth, y)` takes the pixel's height on screen (0 top, 1 bottom); flag 4
  selects the band (a positive, "far" circle on both sides, so the gather's occlusion rule keeps the band sharp).
  Push block gains the three floats (64 bytes). Prefilter and composite pass the row. Verified by: `just shaders`
  (spirv-val), `just shaders-check`.
- [x] 3. Render test: `post-dof --count 4` (band centre 0.5, height 0.3, falloff 0.15, amount 0.3);
  `TiltShiftBlursTheTopAndBottomButNotTheBand`: the wall's stripes lose contrast at the top and bottom, the band's rows
  are unchanged. Verified by: `just test-render-filter CinematicPost`.
- [x] 4. Docs: colour pipeline, post-processing, README and the landing page; log. Verified by: `just docs-build`.
- [x] 5. Gates. Verified by: each exits 0.

## Done when

- The tilt-shift render test passes, validation clean, and the existing DoF tests still pass (the distance mode is
  unchanged).
- `PostProcessSettings.Default` and a default lens are unchanged (`EverythingIsOffByDefaultWithGodotsDefaults`).
- The gates exit 0.
