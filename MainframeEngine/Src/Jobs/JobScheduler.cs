using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace MainframeEngine;

/// <summary>The job system's profiler markers and counter.</summary>
internal static class JobMarkers
{
    /// <summary>A job scheduled without a marker of its own.</summary>
    public static readonly ProfilerMarker Job = new("Job", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);

    /// <summary>A thread completing a job: waiting, with the chunks it runs itself nested inside.</summary>
    public static readonly ProfilerMarker Wait = new("Jobs: wait", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);

    public static readonly ProfilerCounter Scheduled = new("Jobs: scheduled");
}

/// <summary>
/// The job system behind <see cref="Jobs"/> (tests run private ones). A table of reused job slots guarded by one lock;
/// claiming a chunk is lock-free (<see cref="Interlocked.Increment(ref int)"/> on the job's next chunk). Workers are
/// dedicated background threads (not the .NET thread pool, whose queue allocates segments as items pass through it,
/// ADR 0262), started on the first schedule and asleep on the lock's monitor between jobs; a worker takes the oldest
/// job whose dependency has finished and that has chunks left. A thread completing a job runs the unclaimed chunks of
/// that job's dependency chain itself, as thread index 0 (one such thread at a time; another only waits), and never runs
/// unrelated jobs. A job is finished once every chunk was claimed and no thread is still inside it; its slot is then
/// reused under a new generation, so old handles read as completed. A failed job keeps its slot (and its exception)
/// until a handle completes it. Allocation-free once the table has grown and the workers started.
/// Jobs v2 (#439): a job may wait for several others (<see cref="Combine"/>, <see cref="ScheduleGraph"/>: jobs with no
/// chunks that finish when their dependencies have), and jobs are in one of two lanes (<see cref="JobLane"/>): workers
/// take frame jobs first, and leave a background job between chunks when frame work is ready.
/// </summary>
internal sealed class JobScheduler : IDisposable
{
    public const int MaxWorkers = 32;

    // How long a thread without a job looks for one before it sleeps: about what waking it costs.
    private const int SpinMicroseconds = 50;
    private const int SpinsPerLook = 64; // more often, and the lookers slow the threads that schedule and finish jobs
    private static readonly long s_spinTicks = Stopwatch.Frequency * SpinMicroseconds / 1_000_000;

    /// <summary>One worker fewer than the processors (the caller is one), 0 to <see cref="MaxWorkers"/>.</summary>
    public static int DefaultWorkerCount => Math.Clamp(Environment.ProcessorCount - 1, 0, MaxWorkers);

    [ThreadStatic] private static int t_jobDepth; // > 0 while this thread runs a chunk
    [ThreadStatic] private static bool t_inRenderJob; // of a job that the render lane scheduled
    [ThreadStatic] private static bool t_waitedBefore; // this thread's first Monitor.Wait (it allocates) is behind it

    private readonly object _lock = new();
    private readonly AutoResetEvent?[] _beds = new AutoResetEvent?[MaxWorkers + 1]; // what each worker sleeps on, by worker index
    private readonly int[] _asleep = new int[MaxWorkers]; // the sleeping workers, the last to lie down on top (its caches are the warmest)
    private int _asleepCount;
    private int _lookingCount; // workers awake without a job: they see new work by themselves
    private int _waiterCount; // completers waiting on _lock's monitor
    private volatile int _news; // changes, under the lock, whenever a job may have become ready or has finished
    private bool _lockWarm; // a thread has blocked entering _lock: its wait event (it allocates) exists
    private readonly string _threadName;
    private Job[] _slots = [];
    private int[] _free = [];
    private int _freeCount;
    private Job[] _active = new Job[16]; // unfinished jobs in schedule order
    private int _activeCount;
    private readonly bool[] _alive = new bool[MaxWorkers + 1]; // by worker index (1-based)
    private readonly long[] _workerAllocated = new long[MaxWorkers + 1];
    private volatile int _workerCount;
    private bool _started;
    private bool _helperBusy; // thread index 0 is running chunks on some non-worker thread
    private bool _laneHelperBusy; // as well, the render lane's index
    private int _frameActive; // active frame-lane jobs that have chunks: background jobs yield while it is not 0
    private int _visit;
    private int _dependencyCapacity = 2; // of every slot
    private bool _disposed;

    public JobScheduler(int workerCount, string threadName)
    {
        ValidateWorkerCount(workerCount);
        _workerCount = workerCount;
        _threadName = threadName;
    }

    /// <summary>Worker threads; setting it completes every job first. See <see cref="Jobs.WorkerCount"/>.</summary>
    public int WorkerCount
    {
        get => _workerCount;
        set
        {
            ValidateWorkerCount(value);
            ThrowIfInsideJob();
            CompleteAll();
            lock (_lock)
            {
                _workerCount = value;
                if (_started)
                    StartWorkersLocked();
                WakeAllLocked(); // workers numbered past the count stop
            }
        }
    }

    /// <summary>The indices a chunk may run with: 0 for the thread that completes a job, the workers, and the render lane (<see cref="RenderLane"/>).</summary>
    public int ThreadSlots => _workerCount + 2;

    // The render lane completes jobs while the main thread completes others: each has an index, or one could starve without workers.
    private int LaneIndex => _workerCount + 1;

    /// <summary>Whether the calling thread runs a chunk of a job that the render lane did not schedule.</summary>
    internal static bool IsInsideGameJob => t_jobDepth > 0 && !t_inRenderJob;

    /// <summary>
    /// Bytes the worker threads allocated in jobs so far (each worker's total as of the end of its last run, from the end of
    /// its start-up). For the allocation gates: <see cref="GC.GetAllocatedBytesForCurrentThread"/> sees only the calling
    /// thread.
    /// </summary>
    public long WorkerAllocatedBytes
    {
        get
        {
            long total = 0;
            for (var i = 1; i <= MaxWorkers; i++)
                total += Volatile.Read(ref _workerAllocated[i]);
            return total;
        }
    }

    /// <summary>Jobs scheduled so far (for tests).</summary>
    public long ScheduledCount { get; private set; }

    /// <summary>Jobs not finished yet.</summary>
    public int ActiveCount
    {
        get
        {
            lock (_lock)
                return _activeCount;
        }
    }

    public JobHandle Schedule(int chunks, Action<int> body, JobHandle dependsOn, ProfilerMarker marker, JobLane lane = JobLane.Frame)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ScheduleCore(chunks, body, null, dependsOn, marker, lane);
    }

    public JobHandle Schedule(int chunks, IJobChunk job, JobHandle dependsOn, ProfilerMarker marker, JobLane lane = JobLane.Frame)
    {
        ArgumentNullException.ThrowIfNull(job);
        return ScheduleCore(chunks, null, job, dependsOn, marker, lane);
    }

    private JobHandle ScheduleCore(int chunks, Action<int>? body, IJobChunk? chunk, JobHandle dependsOn, ProfilerMarker marker, JobLane lane)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunks);
        ThrowIfInsideJob();
        ThrowIfForeign(dependsOn);
        if (chunks == 0)
            return dependsOn; // nothing to run: done when its dependency is

        JobMarkers.Scheduled.Add(1);
        JobHandle handle;
        AutoResetEvent? bed;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var job = BeginLocked(chunks, body, chunk, marker, lane);
            DependOnLocked(job, dependsOn);
            handle = StartLocked(job);
            bed = AnnounceLocked();
        }

        bed?.Set();
        return handle;
    }

    /// <summary>
    /// A handle that completes when every handle of <paramref name="handles"/> has: fan-in, so one job can wait on
    /// several. It fails when one of them fails. Costs a job slot and no chunk; <c>default</c> when all have completed
    /// already, and the handle itself when only one is still running.
    /// </summary>
    public JobHandle Combine(ReadOnlySpan<JobHandle> handles)
    {
        ThrowIfInsideJob();
        var pending = 0;
        JobHandle only = default;
        foreach (var handle in handles)
        {
            ThrowIfForeign(handle);
            if (handle.Owner is null || (IsCompleted(handle) && !IsFailed(handle)))
                continue;
            pending++;
            only = handle;
        }

        if (pending <= 1)
            return only;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var job = BeginLocked(0, null, null, default, JobLane.Frame);
            foreach (var handle in handles)
                DependOnLocked(job, handle);
            return StartLocked(job);
        }
    }

    /// <summary>
    /// Schedules every node of <paramref name="nodes"/> under one lock: node <c>i</c> runs its chunks once the nodes it
    /// lists as <see cref="JobGraph.Node.After"/> (all with smaller indices) and <paramref name="dependsOn"/> have
    /// finished; a node with no chunks only passes its dependencies on. <paramref name="handles"/> receives one handle
    /// per node. Returns the handle that completes when all of them have.
    /// </summary>
    public JobHandle ScheduleGraph(ReadOnlySpan<JobGraph.Node> nodes, Span<JobHandle> handles, JobHandle dependsOn, JobLane lane)
    {
        ThrowIfInsideJob();
        ThrowIfForeign(dependsOn);
        if (nodes.Length == 0)
            return dependsOn;

        JobMarkers.Scheduled.Add(nodes.Length);
        JobHandle handle;
        AutoResetEvent? bed;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var all = BeginLocked(0, null, null, default, lane);
            for (var i = 0; i < nodes.Length; i++)
            {
                ref readonly var node = ref nodes[i];
                var job = BeginLocked(node.Chunks, null, node.Chunks == 0 ? null : node.Job, node.Marker, lane);
                if (node.After.Length == 0)
                    DependOnLocked(job, dependsOn);
                foreach (var after in node.After)
                    DependOnLocked(job, handles[after]);
                handles[i] = StartLocked(job);
                if (node.IsLast)
                    DependOnLocked(all, handles[i]); // the others are behind a last one
            }

            handle = StartLocked(all);
            bed = AnnounceLocked();
        }

        bed?.Set();
        return handle;
    }

    private void ThrowIfForeign(JobHandle handle)
    {
        if (handle.Owner is { } owner && owner != this)
            throw new ArgumentException("The dependency belongs to another job scheduler.");
    }

    private bool IsFailed(JobHandle handle)
    {
        var job = _slots[handle.Slot];
        return job.Generation == handle.Generation && job.Done && job.Fault is not null;
    }

    private Job BeginLocked(int chunks, Action<int>? body, IJobChunk? chunk, ProfilerMarker marker, JobLane lane)
    {
        ScheduledCount++;
        var job = RentLocked();
        job.Body = body;
        job.Chunk = chunk;
        job.Chunks = chunks;
        job.Next = 0;
        job.Users = 0;
        job.Marker = marker.Id == 0 ? JobMarkers.Job : marker;
        job.Fault = null;
        job.FaultPassed = false;
        job.Done = false;
        job.DependencyCount = 0;
        job.Lane = lane;
        job.OfRender = RenderLane.IsCurrent;
        return job;
    }

    // Makes `job` wait for `dependsOn` if that is still running. When it failed and no handle completed it yet, the new
    // job takes its exception and will not run.
    private void DependOnLocked(Job job, JobHandle dependsOn)
    {
        if (dependsOn.Owner is null || _slots[dependsOn.Slot] is not { } dependency || dependency.Generation != dependsOn.Generation)
            return;
        if (dependency.Done)
        {
            if (dependency.Fault is { } fault)
            {
                job.Fault ??= fault;
                job.FaultPassed = true;
            }

            return;
        }

        if (job.DependencyCount == job.Dependencies.Length)
        {
            // Every slot grows with it: slots take turns, and one that grew later would allocate in some later frame.
            _dependencyCapacity *= 2;
            foreach (var slot in _slots)
            {
                Array.Resize(ref slot.Dependencies, _dependencyCapacity);
                Array.Resize(ref slot.DependencyGenerations, _dependencyCapacity);
            }
        }

        job.Dependencies[job.DependencyCount] = dependency;
        job.DependencyGenerations[job.DependencyCount++] = dependency.Generation;
    }

    // Puts a job set up by BeginLocked and DependOnLocked among the active ones; one that has nothing to run and
    // nothing to wait for is finished here.
    private JobHandle StartLocked(Job job)
    {
        var handle = new JobHandle(this, job.Slot, job.Generation);
        if (job.Fault is not null && job.DependencyCount == 0)
        {
            job.Done = true;
            job.Body = null;
            job.Chunk = null;
            return handle;
        }

        if (job.Chunks == 0 && job.DependencyCount == 0)
        {
            job.Done = true;
            ReleaseLocked(job);
            return default;
        }

        if (_activeCount == _active.Length)
            Array.Resize(ref _active, _activeCount * 2);
        _active[_activeCount++] = job;
        if (job.Lane == JobLane.Frame && job.Chunks > 0)
            _frameActive++;
        return handle;
    }

    // New jobs are in the table. Returns the bed of a worker to wake once the lock is free.
    private AutoResetEvent? AnnounceLocked()
    {
        if (!_started)
        {
            _started = true;
            StartWorkersLocked();
        }

        return NewsLocked();
    }

    // A job may have become ready, or has finished: whoever looks sees it, waiting completers look again, and one sleeping worker is woken when none is
    // looking. That one wakes the next ones (WorkerEntry), so whoever schedules pays for one at most, and a small job is over before the others are up.
    private AutoResetEvent? NewsLocked()
    {
        _news++;
        if (_waiterCount > 0)
            Monitor.PulseAll(_lock);
        return _lookingCount == 0 && _asleepCount > 0 && ReadyLocked() is not null ? RouseLocked() : null;
    }

    // Takes a worker off the sleeping ones; it counts as looking from now on. Null when none sleeps.
    private AutoResetEvent? RouseLocked()
    {
        if (_asleepCount == 0)
            return null;
        _lookingCount++;
        return _beds[_asleep[--_asleepCount]];
    }

    private void WakeAllLocked()
    {
        _news++;
        while (RouseLocked() is { } bed)
            bed.Set();
    }

    // Looks for news without the lock, for as long as waking a thread takes. False when there were none.
    private bool SpinForNews(int seen)
    {
        if (_workerCount >= Environment.ProcessorCount)
            return false; // a spinning thread would keep a working one off its core
        var start = Stopwatch.GetTimestamp();
        do
        {
            if (_news != seen)
                return true;
            Thread.SpinWait(SpinsPerLook);
        }
        while (Stopwatch.GetTimestamp() - start < s_spinTicks);
        return false;
    }

    public bool IsCompleted(JobHandle handle)
    {
        var job = _slots[handle.Slot];
        if (job.Generation != handle.Generation || job.Done)
            return true;
        return job.Generation != handle.Generation; // finished and reused between the two reads
    }

    /// <summary>Waits for <paramref name="handle"/>'s job, running its chain's unclaimed chunks; then rethrows its failure.</summary>
    public void Complete(JobHandle handle, bool rethrow)
    {
        var job = _slots[handle.Slot];
        if (job.Generation != handle.Generation)
            return; // finished (a failed job keeps its generation until completed)
        if (!job.Done)
            WaitFor(job, handle.Generation);

        Exception? fault = null;
        lock (_lock)
        {
            if (job.Generation == handle.Generation && job.Done)
            {
                fault = job.Fault;
                ReleaseLocked(job); // the failure is observed: the slot can go
            }
        }

        if (fault is not null && rethrow)
            ExceptionDispatchInfo.Throw(fault);
    }

    /// <summary>
    /// Waits for every job scheduled so far. Failures were logged when they happened and are not rethrown; failed jobs no
    /// handle completed yet are forgotten too (their exceptions may hold game code that a code reload unloads).
    /// </summary>
    public void CompleteAll()
    {
        while (true)
        {
            JobHandle handle;
            lock (_lock)
            {
                if (_activeCount == 0)
                {
                    foreach (var failed in _slots)
                        if (failed.Done && failed.Fault is not null)
                            ReleaseLocked(failed);
                    return;
                }

                var job = _active[_activeCount - 1];
                handle = new JobHandle(this, job.Slot, job.Generation);
            }

            Complete(handle, rethrow: false);
        }
    }

    /// <summary>Completes every job and stops the workers.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        CompleteAll();
        lock (_lock)
        {
            _disposed = true;
            WakeAllLocked();
        }
    }

    private static void ValidateWorkerCount(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxWorkers);
    }

    private static void ThrowIfInsideJob()
    {
        if (t_jobDepth > 0)
            throw new InvalidOperationException("Jobs cannot be scheduled or completed from inside a job.");
    }

    /// <summary>For a thread whose frames count for the allocation gates, before its first: its first wait for a job allocates.</summary>
    internal void WarmCaller()
    {
        lock (_lock)
            WarmCallerLocked();
    }

    // A thread's first Monitor.Wait allocates its waiter (the gates' 120 B flake). A caller blocks only when a worker is
    // slow, so that first block, and its bytes, fell in whichever gated frame was slow.
    private void WarmCallerLocked()
    {
        if (t_waitedBefore)
            return;
        t_waitedBefore = true;
        Monitor.Wait(_lock, 0);
    }

    private void WaitFor(Job job, int generation)
    {
        ThrowIfInsideJob();
        using var scope = JobMarkers.Wait.Auto();
        var helping = false;
        var onLane = RenderLane.IsCurrent;
        ref var busy = ref onLane ? ref _laneHelperBusy : ref _helperBusy;
        var spun = false; // without news
        lock (_lock)
        {
            WarmCallerLocked();
            try
            {
                while (job.Generation == generation && !job.Done)
                {
                    if (!helping && !busy)
                        busy = helping = true;
                    var ready = helping ? ReadyInTreeLocked(job, ++_visit) : null;
                    if (ready is null)
                    {
                        // Most often a worker is at the last chunk: a sleep would last longer than that takes.
                        var seen = _news;
                        if (!spun)
                        {
                            Monitor.Exit(_lock);
                            try
                            {
                                spun = !SpinForNews(seen);
                            }
                            finally
                            {
                                Monitor.Enter(_lock);
                            }

                            if (seen != _news)
                                continue;
                        }

                        _waiterCount++;
                        Monitor.Wait(_lock);
                        _waiterCount--;
                        spun = false;
                        continue;
                    }

                    ready.Users++;
                    Monitor.Exit(_lock);
                    AutoResetEvent? bed = null;
                    try
                    {
                        RunChunks(ready, onLane ? LaneIndex : 0);
                    }
                    finally
                    {
                        Monitor.Enter(_lock);
                        bed = LeaveLocked(ready);
                    }

                    if (bed is not null)
                        bed.Set();
                }
            }
            finally
            {
                if (helping)
                {
                    busy = false;
                    _news++; // another completer may help now
                    if (_waiterCount > 0)
                        Monitor.PulseAll(_lock);
                }
            }
        }
    }

    // A job among `job` and the jobs it waits for, directly or not, that may run (its own dependencies finished) and
    // has chunks left. `visit` marks the jobs seen, so a job many others wait for is looked at once.
    private static Job? ReadyInTreeLocked(Job job, int visit)
    {
        if (job.Visit == visit)
            return null;
        job.Visit = visit;
        var waiting = false;
        for (var i = 0; i < job.DependencyCount; i++)
        {
            var dependency = job.Dependencies[i];
            if (dependency.Generation != job.DependencyGenerations[i] || dependency.Done)
                continue;
            waiting = true;
            if (ReadyInTreeLocked(dependency, visit) is { } ready)
                return ready;
        }

        return !waiting && Volatile.Read(ref job.Next) < job.Chunks ? job : null;
    }

    // Whether there is more to do than the one chunk of `job` that the calling thread is about to take.
    private bool MoreThanLocked(Job job)
    {
        if (Volatile.Read(ref job.Next) + 1 < job.Chunks)
            return true;
        for (var i = 0; i < _activeCount; i++)
        {
            var other = _active[i];
            if (other != job && Volatile.Read(ref other.Next) < other.Chunks && DependenciesDoneLocked(other))
                return true;
        }

        return false;
    }

    private static bool DependenciesDoneLocked(Job job)
    {
        for (var i = 0; i < job.DependencyCount; i++)
        {
            var dependency = job.Dependencies[i];
            if (dependency.Generation == job.DependencyGenerations[i] && !dependency.Done)
                return false;
        }

        return true;
    }

    // The oldest frame job that may run; a background job only when no frame job can.
    private Job? ReadyLocked()
    {
        Job? background = null;
        for (var i = 0; i < _activeCount; i++)
        {
            var job = _active[i];
            if (Volatile.Read(ref job.Next) >= job.Chunks || !DependenciesDoneLocked(job))
                continue;
            if (job.Lane == JobLane.Frame)
                return job;
            background ??= job;
        }

        return background;
    }

    // Claims and runs chunks of `job` until none are left. The caller counted itself in job.Users first. A worker
    // leaves a background job between chunks when frame work is ready, and looks for work again.
    private void RunChunks(Job job, int thread)
    {
        var yields = job.Lane == JobLane.Background && thread != 0 && thread != LaneIndex;
        var chunk = Interlocked.Increment(ref job.Next) - 1;
        if (chunk >= job.Chunks)
            return;
        using var scope = job.Marker.Auto(); // one zone per run on this thread, not one per chunk
        t_jobDepth++;
        t_inRenderJob = job.OfRender;
        try
        {
            do
            {
                if (Volatile.Read(ref job.Fault) is null)
                {
                    try
                    {
                        if (job.Body is { } body)
                            body(chunk);
                        else
                            job.Chunk!.Execute(chunk, thread);
                    }
                    catch (Exception e)
                    {
                        if (Interlocked.CompareExchange(ref job.Fault, e, null) is null)
                            Log.Error($"[Jobs] A job failed: {e}");
                    }
                }

                if (yields && Volatile.Read(ref _frameActive) > 0 && FrameWorkReady())
                    break;
                chunk = Interlocked.Increment(ref job.Next) - 1; // after a failure: claimed and skipped
            }
            while (chunk < job.Chunks);
        }
        finally
        {
            t_jobDepth--;
        }
    }

    private bool FrameWorkReady()
    {
        lock (_lock)
            return ReadyLocked() is { Lane: JobLane.Frame };
    }

    // Returns the bed of a worker to wake, as NewsLocked does.
    private AutoResetEvent? LeaveLocked(Job job)
    {
        job.Users--;
        return job.Users == 0 && !job.Done && job.Next >= job.Chunks ? FinishLocked(job) : null;
    }

    private AutoResetEvent? FinishLocked(Job job)
    {
        MarkDoneLocked(job);
        RemoveActiveLocked(job);
        if (job.Fault is { } fault)
            PassFaultLocked(job, fault);
        else
            ReleaseLocked(job);
        SettleLocked();
        return NewsLocked();
    }

    private static void MarkDoneLocked(Job job)
    {
        job.Done = true;
        job.Body = null;
        job.Chunk = null;
    }

    // Finishes the jobs that have nothing to run once what they wait for has finished: jobs with no chunks (combined
    // handles, graph nodes with nothing to do) and jobs that wait on a failed one. Those also wait for their other
    // dependencies, so a completed handle always means that everything behind it has stopped.
    private void SettleLocked()
    {
        for (var i = 0; i < _activeCount; i++)
        {
            var job = _active[i];
            if ((job.Chunks != 0 && !job.FaultPassed) || !DependenciesDoneLocked(job))
                continue;
            MarkDoneLocked(job);
            RemoveActiveLocked(job);
            if (job.Fault is { } fault)
                PassFaultLocked(job, fault);
            else
                ReleaseLocked(job);
            i = -1; // the list changed, and others may wait for this one: scan again
        }
    }

    // Jobs waiting on a failed one fail too, without running (SettleLocked finishes them).
    private void PassFaultLocked(Job failed, Exception fault)
    {
        for (var i = 0; i < _activeCount; i++)
        {
            var job = _active[i];
            if (!WaitsForLocked(job, failed))
                continue;
            job.Fault ??= fault;
            job.FaultPassed = true;
        }
    }

    private static bool WaitsForLocked(Job job, Job other)
    {
        for (var i = 0; i < job.DependencyCount; i++)
        {
            if (job.Dependencies[i] == other && job.DependencyGenerations[i] == other.Generation)
                return true;
        }

        return false;
    }

    private void RemoveActiveLocked(Job job)
    {
        var index = 0; // not Array.IndexOf: its first call creates EqualityComparer<Job>.Default, in whichever frame that is
        while (index < _activeCount && _active[index] != job)
            index++;
        if (index == _activeCount)
            return;
        Array.Copy(_active, index + 1, _active, index, _activeCount - index - 1);
        _active[--_activeCount] = null!;
        if (job.Lane == JobLane.Frame && job.Chunks > 0)
            _frameActive--;
    }

    private Job RentLocked()
    {
        if (_freeCount == 0)
        {
            var old = _slots.Length;
            var size = Math.Max(16, old * 2);
            Array.Resize(ref _slots, size);
            Array.Resize(ref _free, size);
            for (var i = size - 1; i >= old; i--)
            {
                _slots[i] = new Job(i, _dependencyCapacity);
                _free[_freeCount++] = i;
            }
        }

        return _slots[_free[--_freeCount]];
    }

    private void ReleaseLocked(Job job)
    {
        job.Generation++;
        job.DependencyCount = 0;
        job.Fault = null;
        _free[_freeCount++] = job.Slot;
    }

    private void StartWorkersLocked()
    {
        for (var index = 1; index <= _workerCount; index++)
        {
            if (_alive[index])
                continue;
            _alive[index] = true;
            _beds[index] ??= new AutoResetEvent(false);
            var thread = new Thread(WorkerEntry) { IsBackground = true, Name = $"{_threadName} {index}" };
            thread.Start(index);
            if (!_lockWarm)
            {
                _lockWarm = true;
                HoldUntilBlocked(thread);
            }
        }
    }

    // A lock's first blocked Enter allocates its wait event (120 B) on the blocked thread, in whichever frame a thread
    // first found the lock held for long: hold it (the caller does) until this new worker blocks on it in its start-up,
    // whose bytes no gate counts.
    private static void HoldUntilBlocked(Thread thread)
    {
        var deadline = Environment.TickCount64 + 1000;
        for (var seen = 0; seen < 2 && Environment.TickCount64 < deadline;)
        {
            Thread.Sleep(1);
            seen = (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0 ? seen + 1 : 0;
        }
    }

    /// <summary>The same for any lock that threads share while an allocation gate counts: blocks a thread of its own on it once.</summary>
    internal static void WarmLock(Lock gate)
    {
        var thread = new Thread(() =>
        {
            lock (gate)
            {
            }
        })
        {
            IsBackground = true,
            Name = "Lock warm-up",
        };
        lock (gate)
        {
            thread.Start();
            HoldUntilBlocked(thread);
        }

        thread.Join();
    }

    private void WorkerEntry(object? state)
    {
        var index = (int)state!;
        Profiler.SetThreadName($"{_threadName} {index}");
        // The start-up bytes (the name), a first run of the chunk path (thread statics), a thread's first wait and the lock's
        // first blocked entry (both allocate; StartWorkersLocked holds the lock for it) count from now, not in whichever gated
        // window this worker first gets a job: jobs scheduled now and then (texture streaming's reads) reach some workers long
        // after the others.
        // Reported relative to the end of that start-up, so a thread the OS starts late, inside a gated window, adds nothing
        // there either; a restarted worker (WorkerCount raised again) continues its index's total.
        RunChunks(new Job(-1, 0) { Chunk = s_warmUp, Chunks = 1 }, index);
        var bed = _beds[index]!;
        lock (_lock)
            bed.WaitOne(0);
        var baseline = GC.GetAllocatedBytesForCurrentThread() - Volatile.Read(ref _workerAllocated[index]);
        Monitor.Enter(_lock);
        _lookingCount++;
        while (!_disposed && index <= _workerCount)
        {
            if (ReadyLocked() is { } job)
            {
                _lookingCount--;
                job.Users++;
                AutoResetEvent? first = null, second = null;
                if (_lookingCount == 0 && MoreThanLocked(job))
                    (first, second) = (RouseLocked(), RouseLocked());
                Monitor.Exit(_lock);
                first?.Set();
                second?.Set();
                try
                {
                    RunChunks(job, index);
                }
                finally
                {
                    Volatile.Write(ref _workerAllocated[index], GC.GetAllocatedBytesForCurrentThread() - baseline);
                    Monitor.Enter(_lock);
                    _lookingCount++; // before the job ends: this worker takes what waited for it
                    LeaveLocked(job);
                }

                continue;
            }

            var seen = _news;
            Monitor.Exit(_lock);
            var news = SpinForNews(seen);
            Monitor.Enter(_lock);
            if (news || _news != seen)
                continue;
            _asleep[_asleepCount++] = index;
            _lookingCount--;
            Monitor.Exit(_lock);
            bed.WaitOne(); // whoever takes it off the list counts it as looking
            Monitor.Enter(_lock);
        }

        _lookingCount--;
        _alive[index] = false;
        Monitor.Exit(_lock);
        Profiler.SetThreadName(null);
    }

    private static readonly IJobChunk s_warmUp = new WarmUp();

    private sealed class WarmUp : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
        }
    }

    private sealed class Job(int slot, int dependencies)
    {
        public readonly int Slot = slot;
        public volatile int Generation = 1;
        public Action<int>? Body;
        public IJobChunk? Chunk;
        public int Chunks;
        public int Next;   // the next chunk to claim (claimed past Chunks by each thread's last try)
        public int Users;  // threads inside RunChunks of this job (under the lock)
        public ProfilerMarker Marker;
        public Exception? Fault;
        public bool FaultPassed; // Fault came from a dependency: this job never runs
        public volatile bool Done;
        public Job[] Dependencies = new Job[dependencies]; // unfinished jobs this one waits for (references kept past their end: generations tell)
        public int[] DependencyGenerations = new int[dependencies];
        public int DependencyCount;
        public JobLane Lane;
        public bool OfRender; // scheduled by the render lane
        public int Visit; // ReadyInTreeLocked's mark
    }
}
