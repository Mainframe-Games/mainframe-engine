# ADR 0368 — Multimeshes of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md#multimeshes

## Context

A `MultiMesh` draws many copies of a mesh from one buffer, which the game or a compute pass fills. Only a node could show one. Entities with a `MeshInstance` are drawn in batches too, but grass by the hundred thousand should not be entities.

## Decision

- **`MultiMeshInstance`, a component of its own**, names the same `MultiMesh` resource and has the settings of `MeshInstance`. `VisibilityRange` works for both.
- **They have no rows in the render world.** A list is read once a frame and every view goes over it. A row is for culling thousands on the workers; of these a game has tens, and each is a draw with its own buffer.
- **Each entity has its own look and buffer**, as each node has. The buffer holds world matrices, so two places need two.
- **The renderer's code for nodes draws them**: the buffer, GPU sources, motion vectors, levels of detail and shadows are one path.

## Alternatives

- **A row per multimesh in `EntityMeshes`:** its looks are shared by mesh and material, and its rows are written by workers. Both would need exceptions.
- **A `MultiMesh` handle in `MeshInstance`:** 8 bytes more in the column that 100,000 crates read.
- **An entity per copy, always:** right for things that move or are hit. Not for what a compute pass places, or for grass.

## Consequences

- Thousands of entities with a `MultiMeshInstance` each cost every view a test, unlike meshes. Fill one multimesh instead.
- It does not dither at the end of its range, like the node.
