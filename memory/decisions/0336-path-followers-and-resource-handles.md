# ADR 0336 — Path followers as entities, and handles for resources in components

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/navigation/paths.md, docs/engine/ecs.md

## Context

Issue #369 wants `PathFollow3D` and `PathFollow2D` as components. A follower needs its curve, and a component cannot hold an object
reference.

## Decision

- **`ResourceHandle<T>` stands for a resource in a component**: an index and a generation in a table per resource type. The table is one for
  the process, so prefabs can carry a handle from one world to another.
- **A resource with a handle stays in memory until `ResourceHandle.Release`.** Counting the components that hold one would cost every spawn,
  copy and despawn.
- **`PathFollower3D` and `PathFollower2D` share the node's maths** (`PathMotion`), so both go to the same places bit for bit. The entity
  is attached to its path with `Parent`, or follows in world space without one.
- **What a node signals is a value of the last step** (`Event`), for the next system to read.
- **The systems are added by the game**, `PathFollowers.AddSystems(tree.Schedules)`, like its own. `Advance` is public for a game that wants its
  followers on the fixed tick.
- **A curve bakes under a lock.** Followers on several workers can be the first to read a changed one.

## Alternatives

- **The curve on the path's entity.** Then every follower looks up another entity, and two paths cannot share a curve as nodes do.
- **Weak handles.** A curve that only entities use would vanish.

## Consequences

- Meshes, materials and animations can use the same handles when their nodes become components.
- A game that streams levels has to release the curves it drops.
