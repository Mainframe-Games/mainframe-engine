# ADR 0367 — Baking ground from components

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/navigation/navigation.md#baking-from-entities

## Context

Ground of entities (ADR 0366) had its meshes and cells from resources that only nodes could bake. The bakers of the nodes read the node tree, and those of the grids ask the physics world cell by cell. `NavigationGrid2D` can also read a tile map live.

## Decision

- **One method, `GroundBaker.Bake(world, ground)`**, for areas and grids in 2D and 3D. It writes into the resource that the component names.
- **A query says what to read.** Without one it is what is attached to an area, or every static body for a grid, as with the nodes. A component on the walls takes the place of a group.
- **It reads components and resources only**, and works out the places from the local transforms. New entities have no body and no global transform until the first step and frame, and a level wants to bake before.
- **Grids are baked from the same outlines and triangles as areas**, tested against each cell. The bakers of the nodes share the code that makes them.
- **Settings of a grid's bake are a component, `GridBake`**, so that a scene keeps them. Those of an area are in its resource already.
- **`WalkableTiles2D` sits beside the `TileLayer`** and has the map's cells as a grid. There is no path to a layer, no copy of its place, and nothing to attach.

## Alternatives

- **Physics queries for grids, as the nodes do:** the same cells to the last one, but a bake would have to wait for a step, or push bodies into the space out of turn.
- **A flag that bakes when the entity comes:** the walls may come later in the same frame. The code that builds a level knows when it is done.
- **Tags instead of a query:** `Bake<Wall>(...)` is shorter, but a query can also leave things out.

## Consequences

- Circles and capsules have 24 corners in 2D, spheres and cylinders 16 in 3D, as in the areas of the nodes. A grid can differ from a physics bake by a cell at such a rim.
- A bake of a grid replaces weights and open doors in its cells.
- There is no out-of-date check for bakes of entities (`SourceHash`): it served the editor.
