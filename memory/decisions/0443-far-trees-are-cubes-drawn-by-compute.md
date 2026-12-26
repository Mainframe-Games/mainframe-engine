# ADR 0443 — Trees at middle distance are cubes that a compute kernel draws

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/voxel-trees.md

## Context

The Forest demo is to run at more than 100 fps at 1440p on an RTX 3070 Ti. After its ground plants got levels of detail it had 9.3 ms of GPU time a frame, of which trees cost about 3.5: 2.5 in the depth prepass and 1.6 in the sun's shadows, less 0.4 for what they hide from the main pass. It is not
the triangles (0.7 million a view) but alpha-tested leaf cards on top of each other. Impostors from 22 m saved 2.5 ms, and looked wrong that near: smooth, flat, with pale edges.

## Decision

- **Cubes of about two pixels** between the meshes and the impostors: `Forest.VoxelDistance`, off by default. They are opaque, have a place in space, and four sizes are baked from the finest mesh.
- **A compute kernel draws them**, not the rasterizer, which shades triangles of a pixel four at a time and would need more of them than the leaf cards have.
- **One run with 64-bit atomics, two with 32-bit ones** (depth, then which cube) on devices that have only those. Two runs took 0.93 ms on the RTX 3070 Ti, about all that was saved in the prepass.
- **Fullscreen passes bring them into the scene's depth, motion and colour**, so that everything after the prepass treats them as meshes.
- **The shadows stay the meshes'.** Without the mesh shadows between 22 and 55 m the demo gained 0.7 ms and lost the shade on its paths.

## Ruled out

- **Cubes as instanced triangles or quads:** about two million primitives a view, more than now.
- **Impostors from nearer, with more views or pixels:** still flat, and still alpha-tested.
- **Clusters with continuous levels of detail** (virtual geometry): it reduces triangles, which are not what costs here.
- **Ray marching a volume for each tree:** many steps through a sparse crown, and a box to shade for every tree on top of each other.

## Added on the way: `ShadowCacheMode.Alternating`

With voxels the sun's shadows were the next largest cost of the Forest: 1.7 ms of 8.4 on an RTX 3070 Ti, nearly all of it trees, for two cascade passes a frame of about the same cost.
The staggered schedule (ADR 0167) assumes 60 fps; above that, cascade 0 can take turns as well. `Alternating` renders one cascade a frame (0 1 0 2 0 1 0 3). `Staggered` is unchanged.
