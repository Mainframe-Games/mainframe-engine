# ADR 0320 — ECS systems are generated from static methods; schedules run them in batches on Jobs

- **Date:** 2026-12-23
- **Status:** accepted for phase 0; the batches and their ticks are superseded by ADR 0321
- **Docs:** docs/engine/ecs.md#systems, docs/engine/ecs.md#schedules, docs/proposals/ecs-migration.md

## Context

The proposal fixes the surface (#358): a system is a static `[System(Schedule.X)]` method whose parameters declare its
access (`in` reads, `ref` writes, `Res<T>`, `Commands`), there are four schedules, order comes from `[After]`, two
writers never run together, and 600 frames give the same world at 0, 1 and 9 workers. How systems are turned into
jobs and how the order is fixed were open.

## Decision

- **The generator emits one `EcsSystem` class per method, nested in the method's partial class**, with the chunk loop
  written out and the access as `Describe` calls. No reflection, delegates or lambdas, so it is trim- and AOT-clean and
  the loop inlines the method. Registration is an explicit `AddSystems(Schedules)` per class, not a module
  initializer: the host decides which systems a world gets.
- **Systems are named `Namespace.Class.Method`**, and that name is the only ordering key: sorted by name, then moved
  for `[After]`/`[Before]`. Component ids are per process, so they take no part in the plan.
- **A schedule is planned into batches**: a system goes in the first batch after every earlier system it conflicts
  with or must follow. A batch is one `Jobs.Schedule` per system, each split by chunk, then all completed. This needs
  nothing from Jobs that 1.x does not have.
- **A system that records commands or writes a resource runs its chunks in order on one thread**, and two systems that
  record commands never share a batch. Each system has its own buffer, applied in system order after its batch. That
  makes spawned entity handles the same on any worker count, which per-thread buffers cannot give.
- **The change tick advances after each batch and again after its commands**, and a system remembers the tick of its
  own batch, so `[Changed]` sees every later write and never its own.
- **Resources are per world, typed, and may be classes.** `Res<T>`/`ResMut<T>` are fetched on the main thread before
  the batch (`Bind`).

## Alternatives

- Per-thread command buffers for parallel systems, sorted before applying: parallel recording, but needs a sort key
  per command and still changes handle order with the chunk split. Revisit if a spawning system shows up in a profile.
- A dependency graph where a system starts when its own predecessors finish: fewer waits than batches, but needs
  fan-in job handles, which Jobs v2 (#439) adds. The plan here is the input that graph needs.
- Module-initializer registration of every system in an assembly: less code in the host, but tests and tools could
  not pick systems, and order of registration would depend on assembly load.

## Consequences

- `Describe` is trusted: a hand-written system that touches what it did not declare can race. Generated systems cannot.
- The greedy plan is not always the fewest batches; `Schedules.Describe` shows what was planned.
- `[System]` methods must be in top-level, non-generic partial types.
