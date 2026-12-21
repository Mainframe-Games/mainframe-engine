# ADR 0293 — Job system: a static, allocation-free parallel-for on one shared worker set, with handles and one dependency

- **Date:** 2026-12-10
- **Status:** accepted
- **Docs:** docs/engine/jobs.md, docs/navigation/navigation.md#async-queries-g310, memory/plans/2026-12-10-job-system.md

## Context

The Crowd game (solarpunk-colonysim, 1M citizens) asked for a public job API (#242). Its own `JobPool` blocked the main
thread for 7–8 ms per frame on the CPU sim path, which is also its headless sim, and `Parallel.For` allocates on every
call, breaking the 0 B/frame rule. The engine already ran private workers for navigation's async queries (ADR 0262), so
a game pool and the engine's pools would oversubscribe the CPU. ADR 0290 applies: the engine adds the hook, the game
keeps the sim.

## Decision

- **A static `Jobs` API in `Src/Jobs`**, like `Profiler` and `Log`, over one internal `JobScheduler` per process.
  `Schedule(chunks, body, dependsOn, marker)` returns a `JobHandle` (a struct of slot and generation); `Complete()` waits
  and the completing thread runs the unclaimed chunks of that job's dependency chain; `Run` is both. Bodies are an
  `Action<int>` or an `IJobChunk` (chunk and thread index) that the caller keeps in a field.
- **One dependency per job**, chains for more; zero chunks returns the dependency.
- **Dedicated background workers**, `ProcessorCount − 1` by default (0 to 32), set by `jobs.workers` in
  `project.mfproj` (format 8) or `Jobs.WorkerCount`; 0 runs every chunk on the completing thread. The thread index gives
  workers 1..N and gives index 0 to one non-worker helper at a time.
- **Failures** are logged, rethrown by `Complete`, and fail dependents without running them.
- **Profiler:** one zone per run of a job on each thread, a wait zone on the completer, named worker lanes.
- **Allocation gates read the workers too:** each worker keeps its `GC.GetAllocatedBytesForCurrentThread` total; the
  unit gate and the render host's gate (every scene) add it.
- **Navigation's async queries run as one job of `QueryWorkerCount` lanes** with per-lane scratch; its threads are gone.

## Ruled out

- A server in `Tree.Servers`: tests and tools have no tree, and two engines in one process would start two pools.
- The .NET thread pool: its global queue allocates segments on Windows (ADR 0262's CI finding).
- A generic struct job path (`Schedule<T>() where T : struct, IJobChunk`): a cached object costs 0 B and per-chunk call
  cost is noise at the Crowd's chunk sizes.
- `JobHandle.Combine`, priorities, work stealing, nested jobs and a `--job-workers` flag: no game asked yet.
- Sharing Jitter2's pool: Jitter2 calls stay in `Src/Physics`, and its pool is tuned for sub-millisecond steps.

## Consequences

- Games start CPU work early in a frame and complete it later with no allocation, headless or not.
- Every allocation gate now fails on worker-thread allocations, which found a latent one in navigation (slot paths
  growing on a lane at a random tick; fixed by sizing them at submission).
- Long background work (loading, saves, image prefetch) must stay off the shared workers or it delays frame jobs.
- Job workers and Jitter2's workers can contend during the physics step; measured per game.

## Revisit when

- A game needs joins of several handles, priorities, or jobs scheduled from jobs.
- Profiles show contention with Jitter2's pool or wake-up latency dominating small jobs.
