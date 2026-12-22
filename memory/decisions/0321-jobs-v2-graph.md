# ADR 0321 — Jobs v2: fan-in, two lanes, and ECS schedules as fixed job graphs

- **Date:** 2026-12-23
- **Status:** accepted for phase 0; the M5 targets of #439 are still to be measured
- **Docs:** docs/engine/jobs.md, docs/engine/ecs.md#schedules, docs/proposals/engine-scaling.md

## Context

ADR 0320 ran an ECS schedule as batches, each waited for in full, because a job could have only one dependency. The
scaling proposal asks for fan-in, two lanes and a graph per schedule that is built once and replayed (#439), with the
1.x `Jobs` API unchanged.

## Decision

- **A job may wait for several others.** `JobHandle.Combine` is a job with no chunks that finishes when its
  dependencies have; `dependsOn` stays a single handle. Every slot's dependency list has the same capacity and they
  grow together, so growth happens once and not in some later frame when a small slot gets its turn.
- **A job behind a failed one still waits for its other dependencies.** It never runs, but it does not count as
  finished before everything behind it has stopped. Otherwise a schedule could move rows under a running system.
- **Two lanes, no numeric priorities.** Workers take the oldest ready frame job, then the oldest ready background job,
  and leave a background job between chunks when frame work is ready.
- **`JobGraph` is internal.** It schedules all nodes under one lock with this frame's chunk counts. Games get graphs
  through `[System]`.
- **A schedule is one graph per stretch between sync points.** Sync points exist only where a system is ordered
  `[After]` one that records commands: an explicit order says "I want to see what it did". A conflict edge does not add
  one, because each sync point stops all systems.
- **Each system has its own change tick, carried by its `ChunkView`s.** With one world tick for systems that run
  together, a write by a later system would carry the tick a `[Changed]` system remembers, and be missed.
- **`[Changed]` counts as a read.** The tick is data another system writes, so the two must be ordered.

## Alternatives

- Waking other threads after a job only when there is work beyond the next chunk: on a 4-core cloud machine a 40-system
  graph gained nothing beyond the noise, and a missed wake-up would hang a frame. Look again with M5 numbers.
- Applying commands after every system that records them: simplest to explain, but every such system would become a
  barrier for the whole schedule.

## Consequences

- `HasChanged(0)` is now true for every tick; before, it turned false once the counter passed 2^31, which more ticks
  per frame would reach sooner.
- Long engine work (scene loading, image prefetch) can move to the background lane; none has yet.
