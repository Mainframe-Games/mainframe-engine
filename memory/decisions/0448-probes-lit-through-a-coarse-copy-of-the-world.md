# ADR 0448 — Probes around the camera are lit through a coarse copy of the world

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/rendering/voxel-gi.md

## Context

The Forest's bounced light was baked: a minute of work, fixed at one time of day but for the relight, and wrong as soon as
a tree is felled. A much larger world is to come, for which a bake is out of the question. The owner asked for voxel GI
after the screen-space one (ADR 0444), which can only see what is on screen: in the forest it changed next to nothing. The
roadmap has it as G22j. Hardware ray tracing is not in the baseline.

## Decision

- **Probes, not cones per pixel.** Surfaces go on reading SH probes from one 3D texture at set 0 binding 6, so every lit
  shader, fog and foliage took it over as it was. Per pixel it costs what baked probes cost.
- **Five grids of voxels around the camera, made again in turn.** One a frame: a steady cost, and what moves or
  disappears needs no bookkeeping.
- **Meshes and trees as points with an area**, as voxel trees have them (ADR 0443), added up by a compute shader. No
  rasterizer pass, no geometry shader, and a tree of 50 000 triangles costs a few hundred points.
- **The terrain as columns of heights.** It is most of what rays meet, and exact at any distance.
- **Its layers of probes follow the ground**, so eight layers do for the space between the grass and the crowns.
- **`VoxelGi` goes before `LightProbes`** and does not replace them: a small, still scene is better off baked.

## Consequences

- `FrameData` grew by two rows (the further cascades), so every surface shader has to be compiled again.
- Half a metre is the finest there is: thin walls leak. Lamps are left for later.
- Its look follows from the sun and the sky, so a game that had tuned a bake has to tune `Energy` and `SkyOcclusion`.
