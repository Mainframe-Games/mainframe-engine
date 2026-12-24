# ADR 0396 — A tree is an entity, a forest is one too, and a collider can hold several shapes

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/worlds/procedural-trees.md#trees-of-entities, docs/physics/physics.md#bodies-of-entities

## Context

`Tree3D` and `TreeScatter` (ADRs 0158, 0172, 0179) made nodes for their levels, batches and trunks. Before the node tree goes (#380) entities need both, with the same look. Three things stood in the way: a `MeshInstance` has one
material and a tree has two, a batch is seen by rules that a `VisibilityRange` does not have, and the trunks of a chunk are one body with many shapes while a `Collider3D` holds one.

## Decision

- **`TreeStand` is the forest without a node or an entity**, as for terrain and water; `TreeScatter` and the service for `Forest`s show it.
- **A forest is one entity, not one for each tree.** Ten thousand entities would each need a row in the render world and a body for something that never changes, and per-tree levels with their fades already come from the vertex
  shader. A tree that has a life of its own is a `TreeInstance`.
- **`TreeInstance` takes a `TreeSpecies`**, not the options, preset, seed, style and materials of `Tree3D` one by one: it is the same list, and it is shared.
- **One handle for the materials of all surfaces** (`SurfaceMaterials`, internal): the levels of a tree are shared by trees of other looks, so the materials cannot be the mesh's. A second handle in every `MeshInstance` would cost all
  entities for what only trees need.
- **`CompoundShape3D` is a resource**, not child entities with colliders: one handle, shared by all bodies that use it, saved like any shape, and nothing to walk when a body is made. It also closes the gap for bodies with several shapes,
  which `mfe scene upgrade` now converts.

## Consequences

- A ray that hits a trunk names the entity of the chunk's trunks, not the tree. No game has asked for the tree yet.
- The generated meshes stay in memory with their species, which a handle holds.
- 2D bodies still hold one shape.
