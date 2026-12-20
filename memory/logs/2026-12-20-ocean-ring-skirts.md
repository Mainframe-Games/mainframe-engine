---
summary: >-
  Ocean3D's ring skirts showed through the blended, depth-write-free water as stripes that moved with the camera (#296).
  The skirts are gone: each clipmap level morphs into the next at its outer edge (Crest's lodAlpha), its odd edge
  vertices on the coarser grid and its waves filtered at the coarser cell, so the levels meet without a crack or step.
---

# 2026-12-20: Ocean3D's levels meet without skirts

Branch `fix/ocean-ring-skirts`. Small fix, no plan (the owner pre-approved the workflow's stops for the issue queue).

## Cause

`Ocean3D.BuildPatch` hung one-cell skirts from every level's outer edge and every ring's hole edge. `WaterMaterial3D`
blends without depth writes, so a skirt under a coarser level is not hidden by it: it is drawn and blended over it, a
band of short vertical streaks at each ring edge (and a pale line over shallow water, where the water is clear). The
skirts were there because the vertex shader filters the waves by the instance's cell size, so a level's edge and the
coarser level's hole edge had different waves (a step), and their vertices differed (T-junctions).

## What changed

- `Ocean3D.BuildPatch`: no skirts. Each vertex's normal is (0, 1 + w, 0), w rising from 0 at half the ring's half
  size + 2 cells to 1 at the outer edge; the outer edge's odd vertices move onto their even neighbour (a coarser-grid
  vertex, since each level is snapped to twice its spacing).
- `Water.vk.vert`: the wave filter's cell is the instance's scale × `clamp(length(normal), 1, 2)`. At a seam both sides
  are the same vertices with the same filter (2 cells of the finer level = 1 of the coarser), so the same waves.
  Unit normals (every other water mesh) are unchanged.
- Host scene `ocean-seams`, render test `OceanGridHasNoSeamsOverBlendedWater`: Ocean3D without displacement from 300 m
  pitched 25° down over the coast equals a flat plane with the same material (clock held, far plane at 15 km): 2.89 % of
  the pixels differed with the skirts, 0.04 % now (threshold 0.1 %). `OceanGridHasNoCracks` passes without skirts.
- `Ocean3DTests.APatchHasAHoleAndMeetsTheCoarserLevelWithoutSkirts` replaces the skirt test.
- `ocean-waves` goldens re-recorded (moltenvk here, lavapipe in Docker): the old ones had the streak band at a ring
  edge.

## Why this way

Crest (Unity's ocean) has no skirts: its vertex shader computes a `lodAlpha` from 0 inside a level to 1 at its outer
edge (taxicab distance) and blends the displacement to the next level's scale; Losasso and Hoppe's geometry clipmaps
blend a transition region the same way. Here the waves are analytic, so blending the filter's cell is enough, and the
edge snap makes the vertices identical. The weight rides in the normal's length so no vertex layout or pipeline changes:
a dedicated attribute (the vertex colour, say) would need the water pipeline's attributes changed for one value.

## Not done

- The grid's outermost edge is open now (it lies past `Extent`, 20 km by default). A horizon skirt only there would
  need a sixth mesh.
- Snapped seam vertices meet bit-exactly when `BaseSpacing` is a power of two (the default 0.25); other spacings can
  differ by a float ulp, sub-pixel.

## State changes

None.
