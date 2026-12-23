# ADR 0337 — Entities find their paths in the navigation step, on the workers

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/navigation/navigation.md, docs/proposals/ecs-migration.md

## Context

The last part of issue #369 is what `NavigationAgent2D` and `NavigationAgent3D` do, for entities. A path has any length and is an array on
the managed heap, which a component cannot hold. The search is the expensive part: hundreds of times the cost of following a path that is there.

## Decision

- **`PathAgent2D` and `PathAgent3D` say where to go and get back the point to move towards.** The rules and the defaults are the nodes': a
  new path for a new target, for a changed map and after a push off the path, and nothing after the arrival until there is a new target.
- **The navigation servers move them on, after the map's sync and before avoidance.** The map does not change until the next sync, so the
  agents are one job: each reads the map, its own scratch and its own path. The result has the same bits on any number of workers.
- **Paths live in the server, in slots.** A slot knows its entity, so a copy of an entity (a prefab, a `Spawn` with the same component)
  gets a path of its own, and the slot of a despawned one goes back to the pool. `PathOf(agent)` reads the points.
- **States instead of signals.** `State` is `Following`, `Arrived`, `Ended` (as near as it gets) or `NoPath`; a system reads it.
- **Detour gets a query per thread.** `DtNavMeshQuery` keeps its search in itself; the mesh is only read.

## Alternatives

- **The path as a buffer in the component.** A fixed one is too short in a maze and wasted on open ground.
- **A system of the game's in `FixedUpdate`.** It would run before the sync and find paths on the map of the tick before.
- **The async requests of ADR 0262.** They keep a slow search off the tick, and deliver a tick later. The agents could use them if a
  crowd's searches ever take longer than a tick allows.

## Consequences

- 64 entities that all find a new path take under a third of the nodes' time on 4 cores; 10,000 that follow theirs take about 0.6 ms.
- A map change still makes every agent on it find a path in one tick, as the nodes do. A thousand agents in a maze make that a hitch.
- An agent on a link heads straight for its far end; a game that wants a jump there looks at the path's `Owners`.
