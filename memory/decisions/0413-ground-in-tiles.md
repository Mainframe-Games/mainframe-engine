# ADR 0413 — Ground in tiles

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/navigation/navigation.md#ground-in-tiles, docs/engine/world-streaming.md#ground-to-walk-on

## Context

ADR 0264 gave each `WalkableArea3D` a Detour mesh of its own, and paths stayed in one. A world that streams (ADR 0411) needs ground that comes with its cells and paths that cross them (#447).

## Decision

- **A tile is an ordinary area** whose `NavigationMesh` has a `TileSize`. It is an entity with one component, so `StreamedCells.Split`, scenes and prefabs carry it without knowing of it.
- **Tiles that fit are one `DtNavMesh`**, which joins their borders itself. Which ones is not said anywhere: same size, layers and vertices per polygon. Its space starts at the cell of the first tile, and all of it moves when the
  world's origin does.
- **A tile is baked around zero and moved when it is loaded**, onto the exact grid, so the same resource can be used in several places and neighbours' borders are the same numbers.
- **Only agents whose way a change crosses search again.** Until now each change of the map did that to all, which a world that streams would do every second or so. Paths that are still good are not made shorter by ground that comes elsewhere.
- **Towards what is not loaded, the straight line decides.** A coarse graph of all cells would find better ways and is left until a game needs it.

## Consequences

- A tile that comes costs the sync half a millisecond. A worker reads it before.
- Agents that ended at a partial path now go on by themselves when the ground changes.
- 2D ground is as before.
