namespace MainframeEngine;

/// <summary>
/// The engine's job system (#242, docs/engine/jobs.md): a parallel-for over chunk indices on one shared set of worker
/// threads, with handles and dependencies. Schedule early, do other work, <see cref="JobHandle.Complete"/> before reading
/// the results. Allocation-free once warm: keep the body (an <see cref="Action{T}"/> or an <see cref="IJobChunk"/>) in a
/// field, never a capturing lambda made per call. Works without an engine (tests, tools, <see cref="HeadlessHost"/>).
/// </summary>
/// <example><code>
/// private readonly Action&lt;int&gt; _step;          // cached once: 0 B per frame
/// private JobHandle _sim;
/// public Crowd() => _step = StepChunk;
/// public void Step() => _sim = Jobs.Schedule(Chunks, _step);   // from a system in FixedUpdate
/// public void Pack() { _sim.Complete(); PackForRender(); }     // from one in Update
/// </code></example>
public static class Jobs
{
    private static JobScheduler? s_shared;
    private static readonly object s_sharedLock = new();

    /// <summary>The automatic worker count: one thread fewer than the processors (the caller is one), 0 to 32.</summary>
    public static int DefaultWorkerCount => JobScheduler.DefaultWorkerCount;

    internal static JobScheduler Shared
    {
        get
        {
            if (Volatile.Read(ref s_shared) is { } shared)
                return shared;
            lock (s_sharedLock)
                return s_shared ??= new JobScheduler(DefaultWorkerCount, "Job worker");
        }
    }

    /// <summary>The shared workers' allocated bytes (<see cref="JobScheduler.WorkerAllocatedBytes"/>); 0, without creating them, before the first use.</summary>
    internal static long WorkerAllocatedBytes => (Volatile.Read(ref s_shared)?.WorkerAllocatedBytes ?? 0) + RenderLane.AllocatedBytes;

    /// <summary>
    /// Worker threads (default <see cref="DefaultWorkerCount"/>; 0 to 32). 0 runs every chunk on the thread that completes
    /// the job. Setting it completes every job first. <c>project.mfproj</c>'s <c>jobs.workers</c> sets it in games.
    /// </summary>
    public static int WorkerCount
    {
        get => Shared.WorkerCount;
        set
        {
            RenderLane.Join(); // the recording's jobs know the count
            Shared.WorkerCount = value;
        }
    }

    /// <summary><see cref="WorkerCount"/> + 2: the range of <see cref="IJobChunk.Execute"/>'s thread index. Besides the workers, the main thread and the render thread run chunks.</summary>
    public static int ThreadSlots => Shared.ThreadSlots;

    /// <summary>
    /// Runs <paramref name="body"/>(chunk) for every chunk in [0, <paramref name="chunks"/>) on the workers, once
    /// <paramref name="dependsOn"/> has completed. <paramref name="marker"/> names the job's profiler zone ("Job" when
    /// default). Not from inside a job.
    /// </summary>
    public static JobHandle Schedule(int chunks, Action<int> body, JobHandle dependsOn = default, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, body, dependsOn, marker);

    /// <inheritdoc cref="Schedule(int, Action{int}, JobHandle, ProfilerMarker)"/>
    public static JobHandle Schedule(int chunks, IJobChunk job, JobHandle dependsOn = default, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, job, dependsOn, marker);

    /// <summary>
    /// Schedules in a <see cref="JobLane"/>: <see cref="JobLane.Background"/> for work no frame waits for, so it never
    /// delays frame jobs.
    /// </summary>
    public static JobHandle Schedule(int chunks, Action<int> body, JobLane lane, JobHandle dependsOn = default, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, body, dependsOn, marker, lane);

    /// <inheritdoc cref="Schedule(int, Action{int}, JobLane, JobHandle, ProfilerMarker)"/>
    public static JobHandle Schedule(int chunks, IJobChunk job, JobLane lane, JobHandle dependsOn = default, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, job, dependsOn, marker, lane);

    /// <summary>Schedules and completes: every chunk has run when this returns. The caller runs chunks too.</summary>
    public static void Run(int chunks, Action<int> body, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, body, default, marker).Complete();

    /// <inheritdoc cref="Run(int, Action{int}, ProfilerMarker)"/>
    public static void Run(int chunks, IJobChunk job, ProfilerMarker marker = default) =>
        Shared.Schedule(chunks, job, default, marker).Complete();

    /// <summary>Waits for every job scheduled so far. Failed jobs were logged; this does not rethrow them.</summary>
    public static void CompleteAll()
    {
        RenderLane.Join(); // its jobs are its own to complete
        Volatile.Read(ref s_shared)?.CompleteAll();
    }
}
