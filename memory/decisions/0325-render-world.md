# ADR 0325 — Mesh instances live in a render world, and nodes report their changes

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md, docs/proposals/ecs-migration.md

## Context

Phase 1 of the ECS migration starts with extraction (#361): the renderer should work from render entities instead of
walking nodes. Every view asked every node for its visibility, mesh, matrix, bounds and range, about 15 ms for 100,000 meshes on
a cloud machine with nothing moving. The draw lists have to stay the same.

## Decision

- **One ECS world per `World3D`, internal to the renderer**, with one entity per `GeometryInstance3D`. Sub-viewports have
  worlds of their own already, and nothing in a game depends on it.
- **Nodes push that they changed; the renderer pulls what.** A setter only puts the node on a list. The values are read
  once per frame, however often they were set.
- **One archetype for all instances, with flags instead of tags.** Rows then keep the order of the node list, so equal sort
  keys give the same frame. Visibility also flips too often to move entities for.
- **Classes that cannot report changes keep being asked for every view** (`ReportsRenderChanges` is false by default). A
  forgotten report then has to be claimed by a class, not discovered as a bug.
- **Mesh changes are found by comparing generations**, once per mesh and frame, because a mesh does not know its nodes.

## Alternatives

- Comparing every node's values with the columns each frame: no reports to forget, but it touches every node, which is the
  cost to remove.
- A back reference from each mesh to its nodes: faster when nothing changes, but another list to keep right.

## Consequences

- A new property the renderer reads must call `MarkRenderDirty`; the comparison test covers the existing ones.
- When everything moves every frame, reading a node into columns first costs more than asking it directly. Phase 2 keeps
  transforms in the ECS and removes that copy.
