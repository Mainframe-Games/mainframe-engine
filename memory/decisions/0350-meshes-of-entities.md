# ADR 0350 — Meshes of entities are rows of the render world, extracted by change ticks

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md#entities, docs/proposals/ecs-migration.md

## Context

A game of systems only (issue #374) needs something to look at. The renderer draws from the columns of a `RenderWorld` ([ADR 0325](0325-render-world.md)), but only nodes put rows
there, and a row pointed at its node for materials and settings. The proposal names a bundle of five components: `MeshRef`, `MaterialRef`, `RenderBounds`, `Visible` and the transforms.

## Decision

- **One component, `MeshInstance`**, with mesh, material, overlay, shadow and visibility, and an optional `VisibilityRange`. The settings are read together and only when a chunk's column
  changed, so splitting them would not save a read, and one component cannot be spawned half.
- **Entities get rows of the same render world** as nodes, so culling, batching, shadows, motion vectors and writing instances are shared, and a box of an entity is in one draw with a box
  of a node. Bounds stay with the renderer: they come from the mesh, which only it has loaded.
- **The renderer pulls.** `EntityMeshes` goes over the game world's chunks before the first view of a frame and skips those whose ticks say nothing changed. What moved is written on the
  workers; new rows and changed settings on the main thread.
- **What looks alike is one `EntityLook`**: the GPU mesh, materials and render set for a mesh, material and overlay. An entity's row has only the number of the set. Looks are
  checked once a frame each, which is how a mesh that changes or finishes loading reaches the entities that show it.
- **A pick returns the entity.** The object id of an entity's row is its index with the highest bit set, which node ids do not reach.

## Alternatives

- **The render columns on the game's entities**: no copy, but the rows of a chunk would then lie by component set and not by area ([ADR 0331](0331-render-chunks-by-area.md)), and culling would
  lose its skipped chunks.
- **A hidden node for each look**, which the renderer would draw many times: less code now, and one more thing to undo when nodes go.

## Consequences

- An entity needs a `GlobalTransform` to have a parent or to be drawn between two physics steps, as anywhere else.
- Skinned meshes are drawn in their bind pose until skeletons are components. Multimeshes, sprites and labels are still nodes only.
- The light probe baker reads nodes only.
