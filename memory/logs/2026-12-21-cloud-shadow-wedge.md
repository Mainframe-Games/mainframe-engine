---
summary: >-
  Issue #299: the cloud field's value noise had a critical point at every point of the scale grid, so a gap between
  cloud shadows could have two straight sides meeting at a point. The field is now gradient noise on rotated, shifted
  lattices; only CloudField changed (the shaders sample the baked texture as before).
---

# 2026-12-21: Cloud shadows without straight-edged wedges

Branch `fix/cloud-shadow-wedge`. Small: no plan.

## What changed

- `CloudField.Noise`: three octaves of tiling gradient (Perlin) noise, quintic fade, base cells 2 scale units wide,
  octaves 2 and 3 on lattices rotated 26.6° and 14° by integer matrices (`[[2, 1], [−1, 2]]`, `[[4, 1], [−1, 4]]`) and
  shifted, gradients hashed from the cell's place in one period so the field still tiles every 8 units. The stretch is
  `smoothstep(−0.25, 0.25, n / 0.875)` (`StretchLow`/`StretchHigh`), which keeps the covered fraction near the coverage.
  `ValueNoise` is gone.
- `clouds.slang`'s header comment (the surface shader locks follow it).
- Tests: `CloudFieldTests.NoCriticalPointSitsOnAGrid` (unit), `CloudShadowTests.ShadowEdgesDoNotPivotOnTheScaleGrid`
  (render; `clouds` variant 21, top-down at a 60 m scale). Both failed on the value noise (0.003 and 0.016 × the mean
  slope) and pass on the new field. The six cloud goldens are re-recorded for moltenvk (the field is a different noise); the lavapipe ones are deleted, for CI to record.
- `docs/design/clouds.md`: the noise, the decision, the tests; the value noise's known issue is gone.

## Why

Reproduced in a copy of the City game at its bench camera (yaw 200°, pitch 48°, 900 m, noon). Clouds, fog, light
shafts, light probes, SSR, SSAO, contact and far shadows toggled one at a time: only the cloud shadow made the wedge,
and the ratio of the frame with and without it showed a shadow edge that runs straight along a world axis. Value
noise with a smoothstep fade has zero slope at its lattice's vertices, and the octaves (periods 8, 16, 32) share the
coarsest lattice's vertices, so the sum is flat at every point of the scale grid with a diagonal Hessian: a saddle
there near the coverage threshold draws the threshold's contour as two axis-aligned straight lines through the vertex.
The tip stayed put because the grid is fixed in the world (the bench clock stops the drift); it sat near the dock by
chance.

## Not done

- The radial streaks the issue saw in the haze from straight above stay: in City with the new field the sea still shows
  streaks radiating from the frame's centre, with fog and light shafts on, while the shadows' edges are rounded. Not
  looked into here.
- The Volumetric tier's clouds and the Layer tier's sheet change shape with the field (the same coverage, different
  clouds): games pinned to a look will see different clouds at the same `CloudOffset`.

## State changes

None.
