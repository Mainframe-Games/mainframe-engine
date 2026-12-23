# ADR 0352 — Events are kept until each reading system has seen them

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/engine/ecs.md#events, docs/proposals/ecs-migration.md

## Context

Nodes tell each other things with signals. Systems have no instance to subscribe with, and a callback in the middle of one would write what the scheduler does not know of. The proposal leaves open whether
a signal becomes a component or a queue. Schedules make a plain queue hard: `FixedUpdate` runs zero, one or several times a frame, so clearing it once a frame loses events for some readers and
repeats them for others.

## Decision

- **`EventWriter<T>` and `EventReader<T>` are system parameters**, planned like a write and a read of a world resource: a reader never runs beside a writer, readers run together, and a writer's chunks run in order.
- **Every reading system has a cursor** in the one queue of its event type. It moves on after the system's run, and events behind all cursors are dropped. So each system sees each event once, in any schedule, and
  nothing has a lifetime to tune.
- **An event nobody reads is not kept.** Engine code can send without asking whether the game listens.
- **Code outside systems** sends with `World.SendEvent` and reads with an `EventCursor<T>` of its own.

## Alternatives

- **Events live for two frames** (Bevy's rule): no cursors to commit, but a fixed-step reader at 200 frames per second misses some, which Bevy patches with a special case.
- **Events as entities**: queries work on them, but each costs a spawn and a despawn, and somebody has to know when all readers are done.

## Consequences

- A cursor that is never read keeps its events: `EventCursor<T>` is disposable. A system's cursor moves on whenever its schedule runs.
- A system that sends events runs on one thread.
