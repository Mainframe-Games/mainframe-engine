# ADR 0392 — A system can take the whole `World`, and then runs alone

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/engine/ecs.md#the-whole-world

## Context

A system says what it touches by its parameters. Some work can not: `GroundBaker.Bake` reads whatever makes a wall, a save goes through the world, a tool spawns and queries in turns. The engine calls such code outside of the schedules, but games of systems had no such place, short of a node or a hook.

## Decision

- **`World` is a system parameter**, and `SystemAccess.WholeWorld()` is its declaration in hand-written systems.
- **The planner gives such a system a segment of its own**: it conflicts with every other system, and there is a sync point on both sides. It runs on the calling thread while nothing iterates, so structural changes are allowed.
- **No components beside it.** A loop over entities would forbid the changes that are the point. The generator reports it (MFG013). Resources, events and `Commands` are fine.

## Alternatives

- **A request that the engine carries out**, such as a component `NeedsBake`: one for each such operation, and nothing for the game's own.
- **A callback on `Commands`** that gets the world at the sync point: the same power, hidden in a system that looks parallel, and a closure per call.

## Consequences

- Each of these systems splits the schedule in every frame, whether it has something to do or not. The docs say to have few.
