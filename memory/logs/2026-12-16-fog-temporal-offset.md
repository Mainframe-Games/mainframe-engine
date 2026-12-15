---
summary: >-
  Volumetric fog reads its temporal history at the texel centres: the march goes along each texel's centre ray
  (unjittered), the temporal pass reprojects that ray. A still view's flicker (no TAA) fell from 0.16 % to 0.02 % of
  pixels over 2 levels at High and from 1.03 % to 0.41 % over 3 levels at Medium (moltenvk; lavapipe 0.36 → 0.07 %,
  1.41 → 0.78 %). Stacked on PR #290.
---

# 2026-12-16: Volumetric fog temporal offset

Branch `fix/fog-temporal-offset`, on top of `fix/cloud-shimmer` (PR #290), which found the bug while fixing the clouds.

## What changed

- `VolumetricFogMarch`: the ray goes through the texel's centre, `(texel + 0.5) × scale`, through the unjittered
  projection (`volumetricUnjitteredRay`, added by #290); the depth is still the top-left pixel's.
- `VolumetricFogTemporal`: reprojects the point on that ray at the surface's distance (the sky: the fog's length) and
  samples the history in its own texel coordinates (its size is the scene's rounded down, so screen uv is not its uv).
- `StillFogDoesNotFlicker` (High and Medium, no TAA, frames 60–67, each against its neighbours' mean); goldens
  `volumetric-fog`, `volumetric-fog-medium` and `forest-mini` re-recorded (moltenvk, lavapipe).
- `docs/design/post-processing.md#volumetric-fog`: the Texels paragraph.

## Decisions

- Stacked on #290: on `main` the clouds still run the fog's temporal pass, so this fix moved the `clouds-volumetric`
  goldens by 11 %; #290 gives the clouds their own pass and re-records those goldens. Merge #290 first.
- No footprint jitter for the fog: measured, it changed nothing (Medium 0.41 % → 0.42 %). The fog has no detail inside a
  texel; what still flickers is the step noise in the sunlit beam.

## Dead ends

- None.

## State changes

- None.
