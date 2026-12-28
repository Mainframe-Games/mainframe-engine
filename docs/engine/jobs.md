# Jobs

## Purpose

How a game, or the engine itself, runs data-parallel CPU work every frame without allocating: a parallel-for over
chunk indices on one shared set of worker threads, with handles, dependencies and completion later in the frame. It
was asked for by the Crowd game's 1M-citizen sim ([#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242),
[ADR 0293](../../memory/decisions/0293-job-system.md)), whose own pool blocked the main thread for 7–8 ms per frame.
`Parallel.For` is no alternative: it allocates on every call.

## From a game

Most code needs no jobs of its own: a [system](ecs.md#systems) already runs over its entities on every core. Jobs are for work that is not
over entities, such as a simulation in arrays:

```csharp
public sealed class CrowdSim // a resource of the world
{
    private static readonly ProfilerMarker Assign = new("Crowd: assign tiers");
    private static readonly ProfilerMarker Steer = new("Crowd: steer");

    private readonly Action<int> _assign, _steer; // cached once: scheduling them allocates nothing
    private JobHandle _sim;

    public CrowdSim()
    {
        _assign = AssignChunk;
        _steer = SteerChunk;
    }

    public void Step()
    {
        _sim.Complete(); // last tick's sim, normally finished long ago
        var tiers = Jobs.Schedule(Chunks, _assign, marker: Assign);
        _sim = Jobs.Schedule(Chunks, _steer, dependsOn: tiers, marker: Steer);
    }

    public void Pack()
    {
        _sim.Complete(); // the render reads positions after this
        PackForRender();
    }

    private void AssignChunk(int chunk) { /* agents [chunk * 16384, (chunk + 1) * 16384) */ }
    private void SteerChunk(int chunk) { /* … */ }
}

public static partial class CrowdSystems
{
    // A system that takes the World runs on the main thread, where jobs can be scheduled.
    [System(Schedule.FixedUpdate)]
    static void Step(World world) => world.Resource<CrowdSim>().Step();

    [System]
    static void Pack(World world) => world.Resource<CrowdSim>().Pack();
}
```

The sim overlaps the rest of the physics tick and every system that runs before `Pack`. To hide all of it,
complete it in the next tick's `FixedUpdate` and accept one frame of latency. `Jobs.Run(chunks, body)` is
schedule-and-complete in one call: the old `JobPool.Run`.

A system that does not take the `World` is a job itself, and a job cannot schedule or complete another.

## Key types

| Type | File | What |
|---|---|---|
| `Jobs` | `Src/Jobs/Jobs.cs` | The static API: `Schedule`, `Run`, `CompleteAll`, `WorkerCount`, `ThreadSlots`, `DefaultWorkerCount` |
| `JobHandle` | `Src/Jobs/JobHandle.cs` | A scheduled job: `IsCompleted`, `Complete()`, `Combine(…)`; a struct of (slot, generation); `default` is completed |
| `IJobChunk` | `Src/Jobs/JobHandle.cs` | A body that is told its thread index: `Execute(int chunk, int thread)` |
| `JobLane` | `Src/Jobs/JobHandle.cs` | `Frame` or `Background`: what workers take first |
| `JobGraph` | `Src/Jobs/JobGraph.cs` | Internal: a fixed set of jobs and their order, scheduled every frame |
| `JobScheduler` | `Src/Jobs/JobScheduler.cs` | Internal: the job table, the workers, waiting; tests run private ones |
| `JobMarkers` | `Src/Jobs/JobScheduler.cs` | The `Job` and `Jobs: wait` markers, the `Jobs: scheduled` counter |
| `JobsProjectSettings` | `Src/Project/ProjectSettings.cs` | The `jobs` section of `project.mfproj` |

`Jobs` is static, like `Profiler` and `Log`, not a server in `Tree.Servers`: worker threads belong to the process, tests
and tools have no tree, and two engines in one process (render tests, a tool that plays a game) must not start two pools.

## API

```csharp
JobHandle Jobs.Schedule(int chunks, Action<int> body, JobHandle dependsOn = default, ProfilerMarker marker = default);
JobHandle Jobs.Schedule(int chunks, IJobChunk job, JobHandle dependsOn = default, ProfilerMarker marker = default);
JobHandle Jobs.Schedule(int chunks, Action<int> body, JobLane lane, JobHandle dependsOn = default, ProfilerMarker marker = default);   // also with an IJobChunk
JobHandle JobHandle.Combine(params ReadOnlySpan<JobHandle> handles);
void Jobs.Run(int chunks, Action<int> body, ProfilerMarker marker = default);   // also with an IJobChunk
void Jobs.CompleteAll();
int Jobs.WorkerCount { get; set; }   // default ProcessorCount − 1, 0 to 32
int Jobs.ThreadSlots { get; }        // WorkerCount + 2: the workers, the main thread and the render thread
```

- **Bodies are cached by the caller.** A capturing lambda allocates when it is made: keep the delegate, or the
  `IJobChunk` object, in a field. The scheduler stores the reference and allocates nothing.
- **Chunks, not items.** The caller picks the chunk size. A chunk is what a thread claims with one
  `Interlocked.Increment`, so size chunks so that one is worth it (thousands of items, not one). A worker that sleeps starts about
  5 µs after the job is scheduled on an M5, one that has just worked sooner; a job of 10 µs or less is cheaper on the
  calling thread.
- **Dependencies.** One `dependsOn` per job: no chunk of the job starts until the dependency has finished. Chains cover
  the Crowd (tiers → steering → flow following). Zero chunks returns `dependsOn` itself.
- **Fan-in.** To wait on several jobs, pass `JobHandle.Combine(a, b, c)` as `dependsOn` (or complete it). The combined
  handle finishes when all of them have; it takes a job slot and runs nothing. If one fails the combined handle fails,
  but only once all have stopped, so a completed handle always means that nothing behind it still runs.
- **Lanes.** `JobLane.Frame` (the default) is work a frame waits for. `JobLane.Background` is work that may take longer
  than a frame: a worker takes a background job only when no frame job is ready, and leaves it between two chunks when
  one becomes ready. A chunk is never interrupted, so split background work into chunks well under a millisecond. A
  thread that completes a background job runs its chunks like any other.
- **Completing.** `Complete()` waits for the job and its dependency chain. The completing thread runs the chain's
  chunks that no worker took yet, oldest job first, and never unrelated jobs, so waiting on a short job never runs a long
  one. `IsCompleted` polls without waiting.
- **The thread index** (`IJobChunk`) lets a body keep scratch per thread without locks: worker *k* is always index *k*,
  and index 0 is the one non-worker thread helping at a time. A second non-worker thread completing at the same moment
  only waits, so no index runs on two threads at once.
- **Failures.** A chunk that throws fails its job: its unclaimed chunks are skipped and the exception is logged
  (`[Jobs] A job failed: …`). `Complete` rethrows it on the completing thread; jobs that depend on it never run and
  their `Complete` rethrows the same exception. A failed job keeps its slot until a handle completes it.
  `CompleteAll` rethrows nothing and forgets failures no handle completed.
- **`WorkerCount` 0** runs nothing in the background: every chunk runs inside `Complete` on the calling thread, with the
  same results. For single-core machines, determinism checks and comparisons. Setting `WorkerCount` completes every job
  first; workers numbered past the new count stop.

## Threading rules

A job may touch only the data its scheduler gave it, and the scheduler does not read or write that data until
`Complete` returns.

| Safe inside a job | Not safe inside a job |
|---|---|
| Its own arrays, spans and objects; `System.Numerics`, `Mathf` and other value-type math | `World` (spawning, `Get`), `SceneTree`, `CallDeferred` |
| `Log.*` (sinks are thread-safe) | Servers: render, physics (queries included), audio, UI, navigation (use `QueryPathAsync`) |
| `ProfilerMarker.Auto()` scopes | RmlUi, `Tr`, `Input` |
| `Tree.Frames.Request*` (`FrameRequests` is thread-safe) | Vulkan and GPU objects (`GpuBuffer`, `Texture2D`, `Mesh` uploads) |
| `ContentFiles` reads, the `ResourceLoader` cache (both thread-safe) | `ResourceLoader.Load` of a type that creates GPU resources |
| | `Jobs.Schedule` / `Complete` (throws `InvalidOperationException` inside a job) |

## Scheduler

- A table of job slots guarded by one lock; it doubles when full (warm-up only). A finished job's slot is reused under
  a new generation, so an old handle reads as completed. Claiming a chunk is lock-free.
- Workers are dedicated background threads, not the .NET thread pool (on Windows its queue allocates 4 KiB segments,
  [ADR 0262](../../memory/decisions/0262-navigation-async-queries.md)). They start on the first schedule, sleep on an
  event of their own between jobs and live for the process; a worker takes the oldest job whose dependency has finished and
  that has chunks left, frame lane first.
- **Waking** ([ADR 0405](../../memory/decisions/0405-workers-wake-each-other.md)): `Schedule` wakes one worker, and none when one is already looking for
  a job. A worker that takes a job while there is more to do wakes up to two others before it starts, so a large job has all of them within
  microseconds and a small one is over before most are up. A thread without a job, or one that waits in `Complete`,
  looks for news for 50 µs before it sleeps; none spins when there are as many workers as processors.
- A worker starts warm: it runs the chunk path once, enters the lock and waits on its event (first waits allocate),
  then reports its allocations from that point on, so neither a job that reaches a worker for the first time nor a
  thread the OS starts late shows start-up bytes in a gated frame. Two more first blocks allocate, and came in
  whichever gated frame was slow (the render gates' 120 B flake): a completing thread's first `Monitor.Wait` (its
  waiter), so it waits once at its first `Complete` that waits (the render thread at its start);
  and the lock's first blocked entry (its wait event, 120 B), so
  the first worker start holds the lock until the new worker blocks on it. The active list is searched without
  `Array.IndexOf`, whose first call creates `EqualityComparer<T>.Default`.
- A job is finished once every chunk was claimed and no thread is still inside it, so `Complete` never returns while a
  worker is still writing.
- `Engine.OnClose` and `HeadlessHost.Dispose` call `CompleteAll` before ending the tree, and `GameAssemblyLoader`
  before unloading game code, so no job outlives the data or code it uses.

- **Fixed graphs** (`JobGraph`, internal): a set of jobs and what each waits for, built once and scheduled every frame
  under one lock, with only the chunk counts changing. A node with 0 chunks still keeps its neighbours in order. ECS
  schedules run on it ([ECS → Schedules](ecs.md#schedules)).

## Settings

`project.mfproj` `jobs` section (format 8; the 7 → 8 step is empty and guards it from older editors):
`{ "workers": 4 }` (0 to 32; missing means automatic). `GameHost` and `HeadlessHost` apply it before the first frame
(`JobsProjectSettings.Apply()`). Game code can set `Jobs.WorkerCount` at any time from outside a job.

## Engine users

- **Navigation** ([Async queries](../navigation/navigation.md#async-queries-g310)): `QueryPathAsync` requests run as one job of
  `QueryWorkerCount` lanes on the shared workers; navigation has no threads of its own.
- **Light probe relight** ([Lighting](../rendering/lighting.md#relighting-with-the-daynight-cycle), ADR 0300): a relightable
  volume of light probes schedules its frame's z slices (one chunk per row, marker `Probes: relight`) and, per sun step, a
  one-chunk sky job; it completes them the next frame and never waits on the sky.
- **Light probe re-bake** ([Lighting](../rendering/lighting.md#re-baking-changed-geometry), ADR 0310): `LightProbeBakes.Invalidate`
  traces its work set in batches of `RebakeProbesPerFrame` probes (one chunk per probe, marker `Probes: re-bake`), one
  batch in flight; a batch not done by the next frame is left running (waited for only with no workers). The bake scene
  it traces is built on a task, not a job.
- **Texture streaming** ([Texture streaming → Swapping an image](../rendering/texture-streaming.md#swapping-an-image), ADR 0302):
  one job a frame of level reads (one chunk per piece of at most 4 MiB, marker `Texture streaming: read`) into mapped
  staging; the next frame completes it before uploading.
- **Procedural locomotion** ([Animation › Crowds](../animation/animation.md#crowds-g1g2d), G1g.2d): the walkers of a tree with
  `UseJobs` solve their poses as one job a frame, 8 walkers a chunk (marker `Locomotion: poses`), between the feet and
  probes and the rig writes, both on the main thread; it is completed at once, so the poses are the same with jobs off.
- **ECS schedules** ([ECS → Schedules](ecs.md#schedules), ADRs 0320 and 0321): one graph node per system, one chunk
  per ECS chunk.
- Long background work still has threads of its own: the scene loader, saves, image prefetch, the recorder. The
  background lane is there for it to move to; nothing has moved yet. Texture streaming's reads and navigation's queries
  still run in the frame lane.
- **3D physics** ([Physics › Threading](../physics/physics.md#threading)): a Jolt step runs on the caller and one job worker for every 300 bodies that are awake.

## Profiler

Each worker's lane is "Job worker *k*". A thread that runs chunks of a job records one zone per run (not per chunk, so
10,000 small chunks do not fill its ring), named by the job's marker or "Job"; the completing thread records
`Jobs: wait` with the chunks it ran nested inside; `Jobs: scheduled` counts jobs per frame. See
[Profiler → Threads](../tools/profiler.md#threads).

## Testing

- `Tests/MainframeEngine.Tests/JobSystem/JobSchedulerTests.cs`: every chunk once, 0 workers on the completing thread,
  dependencies, whole chains, work while the caller works, the allocation gate (`ScheduleAndCompleteAllocateNothing`:
  0 B on the caller and on the workers over 100 rounds of a three-job chain; the first blocks,
  `ACallersFirstBlockingCompleteAllocatesNothing` and `TheFirstBlockedEntryToTheLockAllocatesNothing`), the exclusive
  thread index (two completers at once), failures, stale handles, refusal inside a job, worker-count changes, zero
  chunks; `JobProfilerTests`.
- `JobGraphTests.cs`: combined handles at 0, 1 and 4 workers, failures reaching a combined handle only when all have
  stopped, frame jobs overtaking background jobs, a frame job that waits on background work, a random 40-node graph
  at 0, 1 and 9 workers over 100 replays with changing chunk counts, empty nodes, a failed node, and
  `ReplayingAGraphAllocatesNothing` (500 replays of 40 nodes).
- `AllocationGate` measures one thread, so the scheduler keeps each worker's `GC.GetAllocatedBytesForCurrentThread`
  total (`JobScheduler.WorkerAllocatedBytes`, read after each run). The render host's allocation gate adds it for every
  scene; the `jobs` scene (`JobsTests`) schedules a chain in `FixedUpdate` and completes it in `Update`.
- `HeadlessHostTests.HeadlessRunsJobs`: the same pattern for 120 frames with no window.
- `ProjectSettingsTests.TheJobsSectionRoundTripsAndSetsTheWorkerCount`.
- `JobBenchmarks`, at 0, 1 and the default worker count: a 1M-float parallel-for (limited by memory), one that only
  computes, an empty job's schedule and complete, and a replay of 40 empty nodes.

## Measured

On an M5 with 10 cores (2026-12-24), against the targets of #439:

| | Measured | Target |
|---|---|---|
| Replay of a graph of 40 empty nodes, all workers | 4.1 µs, 0 B | at most 30 µs |
| A loop that only computes, all workers against one thread | 515 µs against 3,220 µs: 6.3× | at least 5× |

A loop limited by memory gains less: 1M floats go from 245 µs to 61 µs, 4×.

How long a job has to be before nine workers pay off, as its time on one thread and with the workers, when jobs come 30 µs apart:

| One thread | With 9 workers | |
|---|---|---|
| 7 µs | 7 µs | the same |
| 16 µs | 7 µs | 2.2× |
| 44 µs | 13 µs | 3.3× |
| 90 µs | 23 µs | 4× |

## Changes from the proposal

- `CompleteAll` also forgets failed jobs no handle completed, and `GameAssemblyLoader` calls it before a code reload
  unloads game code: an unobserved exception could otherwise keep the unloaded assembly alive.
- Navigation also sizes each request's path to the longest any request needed, at submission on the main thread. The
  workers' allocation gate found 4192 B per window: a slot's path grew from 64 to 128 points on whichever lane first got
  a long path, at a random later tick. Navigation's old worker threads did the same, unseen by a gate that read only the
  main thread.
- Navigation submits a new lane job only once the last one finished, and the sync runs any request that arrived after
  every lane stopped pulling (on lane 0's scratch, which no lane uses then).
- Zero chunks returns the dependency's handle (no job), and `JobScheduler.ScheduledCount` exists for tests.
- The benchmark class is `JobBenchmarks`.
- Unit tests live in `JobSystem/`: a `MainframeEngine.Tests.Jobs` namespace hides the `Jobs` class from every test in
  `MainframeEngine.Tests.*`. Games naming a namespace `Jobs` hit the same; qualify it as `MainframeEngine.Jobs`.

## Related docs

- [Navigation → Async queries](../navigation/navigation.md#async-queries-g310), [Profiler](../tools/profiler.md), [Testing](../tools/testing.md)
- [ADR 0293](../../memory/decisions/0293-job-system.md); [ADR 0262](../../memory/decisions/0262-navigation-async-queries.md)
  (the navigation workers this replaced); ADR 0290 (game-pulled engine scope)
