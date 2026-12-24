# ADR 0366 — Ground of entities on the navigation map

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/navigation/navigation.md#ground-of-entities

## Context

Agents of entities find paths (ADR 0337) and avoid (ADR 0335), but the ground under them was still regions, grids and links of nodes. A scene of entities could have no navigation of its own.

## Decision

- **A component for each kind of ground**, with a transform: `WalkableArea2D`, `WalkableArea3D`, `WalkableGrid2D`, `WalkableGrid3D` and `PathLink2D`. The mesh or the cells are a resource that many can share.
- **The map holds parts** (`MapGrid`, `MapMesh2D`, `MapLink2D`, `MapMesh3D`), which nodes and entities fill. Meshes, searches, debug drawing and async queries see parts only, so ground of nodes and of entities joins up.
- **The servers look at every ground entity before each sync** and compare it with its part. An unchanged one costs a comparison, and there are few of them; the map is rebuilt only when something differs.
- **Doors are changed in the `NavigationGridData`** (`SetCellSolid`, `SetCellWeight`). It counts its changes, and writes the text that it is saved as only when that is read.
- **A path names its entities in `OwnerEntities`**, beside `Owners` for nodes, and `PathAgent2D.Link` is the link that an agent is to cross.
- **`AvoidanceObstacle2D.Outline`** takes the outlines of a `NavigationPolygon` as walls. A component cannot hold an array, and that resource already has them.

## Alternatives

- **Change ticks instead of comparing:** a tick says that a chunk was written, not what differs, so the comparison is needed anyway. The resources change without a tick.
- **One component for areas and grids:** half of the fields would mean nothing for the other.
- **A live grid for each entity beside its data, as nodes have:** two places to change a cell, and a component cannot own an object.

## Consequences

- Entities that share a `NavigationGridData` share its doors. A scene that is spawned twice shares it too: give each its own copy where doors differ.
- Baking from entities and grids that follow a tile map come after this one (ADR 0367).
