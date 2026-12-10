# Proposal: Job system (allocation-free parallel-for with handles and dependencies)

**Status:** accepted (owner, 2026-12-10; open questions keep their recommended answers)
**Milestone:** none (game-pulled, ADR 0290): [#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242),
asked for by the Crowd game ([solarpunk-colonysim#1](https://github.com/Mainframe-Games/solarpunk-colonysim/issues/1)).

## Problem

The engine has no public way to run data-parallel CPU work. A game that needs it every frame (a crowd sim, flow-field
updates, instance packing) writes its own worker pool, because `Parallel.For` allocates on every call and breaks the
0 B/frame rule.

The Crowd game's `JobPool` (70 lines: N threads on a `SemaphoreSlim`, chunks claimed from an `Interlocked` counter, a
`CountdownEvent`) is the reference contract. It has two limits:

- `Run` blocks the caller until every chunk is done. Path A of the crowd (1M agents, also the headless sim) costs
  7–8 ms of main-thread time per frame, and that time cannot overlap anything else.
- It is private to one game. The engine's own background work runs on separate threads (navigation query workers,
  ADR 0262; Jitter2's pool), so a game pool and the engine's pools oversubscribe the CPU.

## Goals

- `Jobs.Schedule(chunks, body)` runs `body` once per chunk index on engine-owned workers. It returns a `JobHandle`.
- A job can depend on a handle. `Complete(handle)` waits for it, and the waiting thread helps run its chunks. A game can
  start the sim early in the frame and complete it later.
- 0 B per call after warm-up, on the calling thread and on the workers, under the allocation gate.
- One worker set per process. The default size comes from `Environment.ProcessorCount`. `jobs.workers` in
  `project.mfproj` and `Jobs.WorkerCount` override it.
- The navigation query workers (ADR 0262) run on the shared workers. Navigation keeps no threads of its own.
- Each job appears in the profiler and frame captures, on the lane of each thread that ran it.
- It works headless and in xUnit with no window and no `Engine`.

## Non-goals

- Work stealing, priorities and job affinity. Jobs run in schedule order.
- Long background work: loading, saves, image prefetch, the recorder. These stay on their own threads. A long job on
  the shared workers would delay every frame job behind it.
- Jitter2's worker pool. Jitter2 calls stay inside `Src/Physics`, and its pool is tuned for sub-millisecond steps.
  [Risks](#risks) covers the overlap.
- Scheduling or completing from inside a job (nested jobs).
- A generic struct job path (`Schedule<T>() where T : struct, IJobChunk`). An `IJobChunk` held in a cached object
  allocates nothing. Per-chunk dispatch cost does not matter at the Crowd's 16,384-agent chunks. See
  [Open questions](#open-questions).
- Burst-style safety checks on the data a job reads and writes. The threading rules below are a contract, not a check.

## Design

### Where it lives

`MainframeEngine/Src/Jobs/`, namespace `MainframeEngine`, with its own design page (`docs/design/jobs.md` when built):

| File | What |
|---|---|
| `Jobs.cs` | The static public API: a facade over one shared `JobScheduler` |
| `JobHandle.cs` | The handle: a struct of (slot, generation) |
| `IJobChunk.cs` | The body interface for jobs that need the thread index |
| `JobScheduler.cs` | Internal: the job table, the workers and their wake-up |
| `JobMarkers.cs` | The engine's profiler markers for jobs |

Why not `Src/Core`: jobs are a subsystem with their own doc, like `Src/Saves` and `Src/Navigation`. `Src/Core` holds the
engine loop and the content file system.

Why static and not a server in `Tree.Servers`: worker threads belong to the process, not to a tree. Tests and tools have
no tree. Two engines in one process (the editor's play mode, render tests) must not start two pools. `Profiler` and
`Log` are static for the same reasons. The internal `JobScheduler` is an instance, so a test can run a private one
without touching the shared one.

### API

```csharp
public static class Jobs
{
    /// Worker threads. Default: ProcessorCount − 1, from 0 to 32. 0 runs every job on the thread that completes it.
    /// Setting it completes every job first.
    public static int WorkerCount { get; set; }

    /// WorkerCount + 1: the range of the thread index passed to IJobChunk.Execute.
    public static int ThreadSlots { get; }

    public static JobHandle Schedule(int chunks, Action<int> body, JobHandle dependsOn = default,
        ProfilerMarker marker = default);
    public static JobHandle Schedule(int chunks, IJobChunk job, JobHandle dependsOn = default,
        ProfilerMarker marker = default);

    /// Schedule + Complete: the Crowd's JobPool.Run.
    public static void Run(int chunks, Action<int> body, ProfilerMarker marker = default);
    public static void Run(int chunks, IJobChunk job, ProfilerMarker marker = default);

    /// Waits for every job scheduled so far.
    public static void CompleteAll();
}

public interface IJobChunk
{
    /// thread: 0 for the thread that is completing the job, 1..WorkerCount for the workers. Use it to index scratch.
    void Execute(int chunk, int thread);
}

public readonly struct JobHandle
{
    public bool IsCompleted { get; }  // default(JobHandle) is completed
    public void Complete();           // waits and helps; rethrows a chunk's exception
}
```

- **Bodies are cached by the caller.** A lambda that captures allocates when it is created. The docs show the delegate
  or `IJobChunk` object kept in a field, as the Crowd does now. The scheduler stores the reference and allocates
  nothing.
- **Chunks, not items.** The caller picks the chunk size, as `JobPool` does. A chunk is the unit a thread claims (one
  `Interlocked.Increment`).
- **Dependencies:** one `dependsOn` per job. No chunk of a job starts until its dependency has finished. A chain covers
  the Crowd (tiers → steering → flow following). Joining two handles is an [open question](#open-questions).
- **The thread index** exists so a body can keep scratch per thread without locks. Navigation needs this. Worker *k*
  always has index *k*. Index 0 is the one non-worker thread helping at a time. If a second non-worker thread completes
  a job at the same moment, it waits and does not help, so index 0 never runs on two threads at once.
- **Exceptions:** a chunk that throws marks its job faulted. The job's unclaimed chunks are skipped, and the exception
  is logged (`Log.Error`). `Complete` rethrows it on the completing thread. Dependents of a faulted job do not run, and
  their `Complete` rethrows the same exception.
- **Main thread or not:** `Schedule` and `Complete` can be called from any thread except a job worker. A worker that calls
  them gets an `InvalidOperationException`, because a worker waiting on a job could deadlock the pool.
- **`WorkerCount` 0** runs nothing in the background: every chunk runs inside `Complete` on the calling thread, with
  the same results. Use it for single-core machines, determinism checks and the comparisons in benchmarks.

### Scheduler

- A table of job slots (body, chunk count, next chunk, chunks left, dependency, marker, fault, generation). It grows by
  doubling when full, which allocates only during warm-up. A finished job's slot is reused, and its generation bumps,
  so an old handle reads as completed. A faulted slot is kept until its handle is completed.
- One lock guards the table. Claiming a chunk is lock-free (`Interlocked.Increment` on the job's next chunk). Workers
  sleep on a `Monitor`. `Schedule` and each job's completion wake them (`PulseAll`). The workers are dedicated background
  threads, not the .NET thread pool: on Windows the pool's queue allocates 4 KiB segments (ADR 0262).
- A worker takes the oldest ready job with chunks left. A ready job is one whose dependency has finished.
- `Complete(h)` runs the unclaimed chunks of `h`'s dependency chain, oldest first, on the calling thread. When none are
  left it waits on the monitor. It never runs unrelated jobs, so waiting on a short job never runs a long one.
- Workers start on the first `Schedule`. They live for the process (background threads). `Engine.OnClose` and
  `HeadlessHost` call `CompleteAll` before freeing the tree, so no job outlives the data it reads.

### Profiler

- Workers call `Profiler.SetThreadName("Job worker k")` once, so their lanes record and show in the overlay, the
  editor's Profiler tab and `--profile-trace`.
- A thread that runs one or more chunks of a job records one zone for that run, named by the job's `marker`. A job
  scheduled without a marker records as `JobMarkers.Job` ("Job"). One zone per run, not per chunk, so 10,000 small
  chunks do not fill a thread's ring.
- A wait records `JobMarkers.Wait` ("Jobs: wait") on the completing thread, with the chunks it ran nested inside.
- A counter `Jobs: scheduled` counts jobs per frame.

### Settings

- `project.mfproj` gets a `jobs` section: `{ "workers": n }`. `null` or missing means automatic; the range is 0 to 32.
  The format goes 7 → 8, an empty upgrade step, as 6 → 7 did for `navigation`, so an older editor rejects the file
  instead of dropping the section.
- `GameHost` and `HeadlessHost` apply it before the first frame, through `JobsProjectSettings.ApplyTo()`.
- Game code can set `Jobs.WorkerCount` at any time from a non-worker thread. It completes all jobs first.

### Navigation on the shared workers (ADR 0262)

`NavigationQueryWorkers` keeps its contract: requests run between syncs, and results are delivered at the next sync in
submission order. It changes how the requests run:

- Its threads go. On `Submit`, if no navigation job is running, it schedules one job of `L` chunks, called lanes.
  `L = QueryWorkerCount`: the setting keeps its name and default (a quarter of the processors, from 1 to 4) and now caps
  the parallel lanes. Each lane pulls request slots from navigation's own counter until none are left, with that lane's
  own `NavigationQueryScratch`. A request submitted after every lane has stopped pulling starts a new job.
- Scratch belongs to a lane, not a thread, so memory stays as today's: at most `L` grid scratches. `Submit`, on the main
  thread, grows every lane's scratch to the largest grid and mesh it has seen. Growth then happens on the main thread
  when a bigger map first appears, never at a random later tick on whichever thread ran the lane. Today the main
  thread's own scratch grew at random ticks, and Windows CI saw it.
- `Complete()` at the sync completes the job (the main thread helps with unclaimed lanes), then delivers results as
  today.
- `QueryWorkerCount = 0` still runs every request on the main thread at the sync.

### Threading rules (for the design page)

A job may touch only the data its scheduler gave it. The scheduler does not read or write that data until `Complete`
returns.

| Safe inside a job | Not safe inside a job |
|---|---|
| Its own arrays, spans and objects; `System.Numerics`, `Mathf` and other value-type math | Any `Node` member, `SceneTree`, signals, `CallDeferred` |
| `Log.*` (sinks are thread-safe) | Servers: render, physics (queries included), audio, UI, navigation (use `QueryPathAsync`) |
| `ProfilerMarker.Auto()` scopes | RmlUi, `Tr`, `Input` |
| `Tree.Frames.Request*` (`FrameRequests` is thread-safe) | Vulkan and GPU objects (`GpuBuffer`, `Texture2D`, `Mesh` uploads) |
| `ContentFiles` reads, the `ResourceLoader` cache (both thread-safe) | `ResourceLoader.Load` of a type that creates GPU resources |
| | `Jobs.Schedule` / `Complete` (throws on a worker) |

### Example (for the design page)

```csharp
public sealed partial class CrowdSim : Node
{
    static readonly ProfilerMarker Assign = new("Crowd: assign tiers");
    static readonly ProfilerMarker Steer = new("Crowd: steer");

    readonly Action<int> _assign, _steer; // cached: 0 B per frame
    JobHandle _sim;

    public CrowdSim() { _assign = AssignChunk; _steer = SteerChunk; }

    public override void OnPhysicsProcess(double delta)
    {
        _sim.Complete(); // last tick's sim, normally finished long ago
        var tiers = Jobs.Schedule(Chunks, _assign, marker: Assign);
        _sim = Jobs.Schedule(Chunks, _steer, dependsOn: tiers, marker: Steer);
    }

    public override void OnProcess(double delta)
    {
        _sim.Complete(); // the render reads positions after this
        PackForRender();
    }

    void AssignChunk(int chunk) { /* agents [chunk * 16384, …) */ }
    void SteerChunk(int chunk) { /* … */ }
}
```

The sim now overlaps the rest of the physics tick and every `OnProcess` that runs before this node's. To hide all of
it, complete the sim in the next frame's `OnPhysicsProcess` and accept one frame of latency.

## Scenarios

Tests live in `Tests/MainframeEngine.Tests/Jobs/`. Each runs a private `JobScheduler` unless it is about the shared
one.

- Given a scheduler with 3 workers, when `Run(1000, body)` runs, then `body` ran once for each index in [0, 1000).
  Test: `RunCoversEveryChunkOnce`.
- Given 0 workers, when a job is scheduled, then nothing runs until `Complete`, and then every chunk runs on the
  calling thread with thread index 0. Test: `ZeroWorkersRunOnTheCompletingThread`.
- Given job B scheduled with `dependsOn: A`, when both run, then no chunk of B starts before the last chunk of A ends.
  Test: `DependentStartsAfterItsDependency`.
- Given a chain A → B → C on a busy scheduler, when the caller completes C only, then A, B and C have all finished.
  Test: `CompleteWaitsForTheWholeChain`.
- Given a scheduled job, when the caller does other work and calls `Complete` later, then the job ran on the workers
  meanwhile (it is already completed, or `Complete` ran fewer chunks than the total). Test: `ScheduleRunsWhileTheCallerWorks`.
- Given a warmed-up scheduler, when 100 rounds of a three-job chain are scheduled and completed, then the calling thread
  allocates 0 B (`AllocationGate.SmallestWindow`) and the workers allocate 0 B (the scheduler's per-worker
  `GC.GetAllocatedBytesForCurrentThread` totals). Test: `ScheduleAndCompleteAllocateNothing`.
- Given an `IJobChunk` body, when it runs, then every thread index is within `[0, ThreadSlots)`, and no two threads ran
  with the same index at once. Test: `ThreadIndexIsExclusive`.
- Given two non-worker threads completing the same job at once, when it finishes, then both return, and index 0 never
  ran on both at once. Test: `TwoCompletersShareIndexZeroSafely`.
- Given a chunk that throws, when the job is completed, then `Complete` rethrows that exception, the dependent job's
  body never ran, and the dependent's `Complete` rethrows it too. Test: `FaultSkipsDependentsAndRethrows`.
- Given a handle whose job finished and whose slot was reused by a new job, when the old handle is read, then
  `IsCompleted` is true and `Complete` returns at once. Test: `StaleHandleIsCompleted`.
- Given a worker running a chunk, when that chunk calls `Jobs.Schedule` or `Complete`, then it throws
  `InvalidOperationException`. Test: `WorkersCannotScheduleOrComplete`.
- Given jobs in flight, when `WorkerCount` changes, then those jobs complete first, and later jobs use the new count.
  Test: `WorkerCountChangeCompletesFirst`.
- Given a `project.mfproj` with `"jobs": { "workers": 2 }`, when it is loaded and applied, then `Jobs.WorkerCount` is 2.
  A format 7 file upgrades to 8 with no `jobs` section. `"workers": 33` is rejected with a `jobs.workers` error. Tests:
  `ProjectSettingsTests.JobsSection*`, `ProjectSettingsFormatTests.Upgrade7To8`.
- Given the profiler recording, when a job with a marker runs on two workers, then each worker's lane has one zone with
  that marker for the frame, and the completing thread has a `Jobs: wait` zone. Test: `JobsRecordZonesPerThread`.
- Given navigation with 2 lanes and 50 async queries in a tick, when the next sync runs, then the results equal those of
  the 0-lane run in submission order, and no navigation thread exists. Test: `NavigationQueryWorkersTests` (the existing
  ones keep passing) plus `QueriesRunOnSharedJobWorkers`.
- Given a warmed-up map with 4 lanes, when queries run for 100 ticks, then the main thread and the workers allocate 0 B.
  Test: the existing navigation async gate, extended to read the workers' totals.

## Testing

- **Allocation gate, unit:** `ScheduleAndCompleteAllocateNothing` and the navigation gate read the workers' allocation
  too, not only the calling thread. `AllocationGate` measures one thread, so the scheduler keeps an internal per-worker
  total. Reading `GC.GetAllocatedBytesForCurrentThread()` after each run costs a few nanoseconds and allocates nothing.
- **Allocation gate, render host:** a `jobs` render-host scene, `DOTNET_TieredCompilation=0`. A node schedules a
  two-job chain in `OnPhysicsProcess` and completes it in `OnProcess`. The gate checks the main thread and the worker
  totals, so tier-0 boxing on either side fails it.
- **Headless:** a `HeadlessHost` test runs that node for 120 frames with no window. Test: `HeadlessRunsJobs`.
- **Benchmark:** `JobsBenchmark` in `Tests/MainframeEngine.Benchmarks`: a 1M-element parallel-for at 0, 1 and N workers,
  plus the cost of scheduling an empty job. Recorded in `baseline.json` on the quiet machine; it gates nothing.
- **Gates:** every gate in `.agents/workflow.md`.

## Human checklist

- [ ] The Crowd's path A on the engine API, once released: main-thread time per frame falls from 7–8 ms toward the
  scheduling cost when the sim is completed late. Measured in the game repo with the profiler.
- [ ] A frame capture of that run shows a lane per job worker with readable zones.

## Task list

- [ ] Phase 1: `Src/Jobs` (scheduler, handles, dependencies, faults, thread index), `Jobs` facade, profiler zones,
  unit tests and the allocation gate.
- [ ] Phase 2: the `jobs` section of `project.mfproj` (format 8), `GameHost`/`HeadlessHost` apply it, `CompleteAll` at
  shutdown, the render-host gate scene, the headless test.
- [ ] Phase 3: navigation query lanes on the shared workers; ADR 0262's threads removed; `navigation.md` updated.
- [ ] Phase 4: `docs/design/jobs.md` (API, threading rules, example), `JobsBenchmark`, AGENTS.md project structure,
  landing page and README feature lines, an ADR through `mf-decide`.

## Risks

- **Oversubscription with Jitter2.** The physics step runs on the main thread with Jitter2's own workers. Game jobs
  scheduled before it, on `ProcessorCount − 1` job workers, compete for the same cores. The Crowd schedules in
  `OnPhysicsProcess`, which runs before the step in the same tick. Measure it in the Crowd. A game can lower
  `jobs.workers` or turn off `physics.3d.multiThreaded`. Sharing Jitter2's pool is not in this proposal.
- **Wake-up latency.** Waking a worker through a `Monitor` takes tens of microseconds. That is noise for millisecond
  jobs, and a loss for jobs of a few microseconds. The docs say to size chunks so a job is worth it, and the benchmark
  measures the cost of an empty job.

## Open questions

All for the owner:

1. **Joining handles.** Add `JobHandle.Combine(a, b)` (a job with two dependencies) now, or wait until a game asks?
   Recommended: wait. The Crowd needs only a chain.
2. **A struct job path** (`Schedule<T>(int, ref T) where T : struct, IJobChunk`, no delegate or interface call).
   Recommended: no. A cached object costs 0 B, and per-chunk call cost is noise at the Crowd's chunk sizes.
3. **A `--job-workers <n>` GameHost flag** next to the `project.mfproj` key, for dedicated servers on shared machines.
   Recommended: no until a server asks; `project.mfproj` and `Jobs.WorkerCount` cover start-up.
4. **Navigation in this PR (Phase 3).** The issue asks for sharing only "where practical". Recommended: yes. It removes
   the one other pool the engine owns and proves the thread index on a real client. If it slips, it becomes its own PR.

## Related

- Issue [#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242); the Crowd's `game/Crowd/Src/Sim/JobPool.cs`
  and its ADR 0001 (solarpunk-colonysim).
- ADR 0262 and `docs/design/navigation.md#async-queries-g310`: the navigation workers this replaces.
- ADR 0290: game-pulled engine scope.
- `docs/design/profiler.md`: thread lanes, `SetThreadName`, trace export.
- `docs/design/testing.md`: the allocation gates.
