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
/// </summary>
internal sealed class JobScheduler : IDisposable
{
    public const int MaxWorkers = 32;

    /// <summary>One worker fewer than the processors (the caller is one), 0 to <see cref="MaxWorkers"/>.</summary>
    public static int DefaultWorkerCount => Math.Clamp(Environment.ProcessorCount - 1, 0, MaxWorkers);

    [ThreadStatic] private static int t_jobDepth; // > 0 while this thread runs a chunk
    [ThreadStatic] private static bool t_waitedBefore; // this thread's first Monitor.Wait (it allocates) is behind it

    private readonly object _lock = new();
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
                Monitor.PulseAll(_lock); // workers numbered past the count stop
            }
        }
    }

    public int ThreadSlots => _workerCount + 1;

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

    public JobHandle Schedule(int chunks, Action<int> body, JobHandle dependsOn, ProfilerMarker marker)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ScheduleCore(chunks, body, null, dependsOn, marker);
    }

    public JobHandle Schedule(int chunks, IJobChunk job, JobHandle dependsOn, ProfilerMarker marker)
    {
        ArgumentNullException.ThrowIfNull(job);
        return ScheduleCore(chunks, null, job, dependsOn, marker);
    }

    private JobHandle ScheduleCore(int chunks, Action<int>? body, IJobChunk? chunk, JobHandle dependsOn, ProfilerMarker marker)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunks);
        ThrowIfInsideJob();
        if (dependsOn.Owner is { } owner && owner != this)
            throw new ArgumentException("The dependency belongs to another job scheduler.", nameof(dependsOn));
        if (chunks == 0)
            return dependsOn; // nothing to run: done when its dependency is

        JobMarkers.Scheduled.Add(1);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ScheduledCount++;
            var job = RentLocked();
            job.Body = body;
            job.Chunk = chunk;
            job.Chunks = chunks;
            job.Next = 0;
            job.Users = 0;
            job.Marker = marker.Id == 0 ? JobMarkers.Job : marker;
            job.Fault = null;
            job.Done = false;
            job.Dependency = null;
            var handle = new JobHandle(this, job.Slot, job.Generation);

            if (dependsOn.Owner is not null && _slots[dependsOn.Slot] is var dependency && dependency.Generation == dependsOn.Generation)
            {
                if (!dependency.Done)
                {
                    job.Dependency = dependency;
                    job.DependencyGeneration = dependency.Generation;
                }
                else if (dependency.Fault is { } fault)
                {
                    // Failed and not completed yet: this one fails with it, without running.
                    job.Fault = fault;
                    job.Done = true;
                    job.Body = null;
                    job.Chunk = null;
                    return handle;
                }
            }

            if (_activeCount == _active.Length)
                Array.Resize(ref _active, _activeCount * 2);
            _active[_activeCount++] = job;
            if (!_started)
            {
                _started = true;
                StartWorkersLocked();
            }

            Monitor.PulseAll(_lock);
            return handle;
        }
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
            Monitor.PulseAll(_lock);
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

    private void WaitFor(Job job, int generation)
    {
        ThrowIfInsideJob();
        using var scope = JobMarkers.Wait.Auto();
        var helping = false;
        lock (_lock)
        {
            // A thread's first Monitor.Wait allocates its waiter (the gates' 120 B flake). A caller blocks only when a
            // worker is slow, so that first block, and its bytes, fell in whichever gated frame was slow: warm it now.
            if (!t_waitedBefore)
            {
                t_waitedBefore = true;
                Monitor.Wait(_lock, 0);
            }

            try
            {
                while (job.Generation == generation && !job.Done)
                {
                    if (!helping && !_helperBusy)
                        _helperBusy = helping = true;
                    var ready = helping ? ReadyInChainLocked(job) : null;
                    if (ready is null)
                    {
                        Monitor.Wait(_lock);
                        continue;
                    }

                    ready.Users++;
                    Monitor.Exit(_lock);
                    try
                    {
                        RunChunks(ready, 0);
                    }
                    finally
                    {
                        Monitor.Enter(_lock);
                        LeaveLocked(ready);
                    }
                }
            }
            finally
            {
                if (helping)
                {
                    _helperBusy = false;
                    Monitor.PulseAll(_lock); // another completer may help now
                }
            }
        }
    }

    // The first job of `job`'s dependency chain that may run (its own dependency finished), if it has chunks left.
    private static Job? ReadyInChainLocked(Job job)
    {
        while (job.Dependency is { } dependency && dependency.Generation == job.DependencyGeneration && !dependency.Done)
            job = dependency;
        return Volatile.Read(ref job.Next) < job.Chunks ? job : null;
    }

    private Job? ReadyLocked()
    {
        for (var i = 0; i < _activeCount; i++)
        {
            var job = _active[i];
            if (Volatile.Read(ref job.Next) < job.Chunks
                && (job.Dependency is not { } dependency || dependency.Generation != job.DependencyGeneration || dependency.Done))
                return job;
        }

        return null;
    }

    // Claims and runs chunks of `job` until none are left. The caller counted itself in job.Users first.
    private static void RunChunks(Job job, int thread)
    {
        var chunk = Interlocked.Increment(ref job.Next) - 1;
        if (chunk >= job.Chunks)
            return;
        using var scope = job.Marker.Auto(); // one zone per run on this thread, not one per chunk
        t_jobDepth++;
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

                chunk = Interlocked.Increment(ref job.Next) - 1; // after a failure: claimed and skipped
            }
            while (chunk < job.Chunks);
        }
        finally
        {
            t_jobDepth--;
        }
    }

    private void LeaveLocked(Job job)
    {
        job.Users--;
        if (job.Users == 0 && !job.Done && job.Next >= job.Chunks)
            FinishLocked(job);
    }

    private void FinishLocked(Job job)
    {
        job.Done = true;
        job.Body = null;
        job.Chunk = null;
        RemoveActiveLocked(job);
        if (job.Fault is { } fault)
            FailDependentsLocked(job, fault);
        else
            ReleaseLocked(job);
        Monitor.PulseAll(_lock);
    }

    // Jobs waiting on a failed one fail too, without running (and so do theirs).
    private void FailDependentsLocked(Job failed, Exception fault)
    {
        for (var i = 0; i < _activeCount; i++)
        {
            var job = _active[i];
            if (job.Dependency != failed || job.DependencyGeneration != failed.Generation)
                continue;
            job.Fault = fault;
            job.Done = true;
            job.Body = null;
            job.Chunk = null;
            RemoveActiveLocked(job);
            FailDependentsLocked(job, fault);
            i = -1; // the list changed: scan again
        }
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
                _slots[i] = new Job(i);
                _free[_freeCount++] = i;
            }
        }

        return _slots[_free[--_freeCount]];
    }

    private void ReleaseLocked(Job job)
    {
        job.Generation++;
        job.Dependency = null;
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

    private void WorkerEntry(object? state)
    {
        var index = (int)state!;
        Profiler.SetThreadName($"{_threadName} {index}");
        // The start-up bytes (the name), a first run of the chunk path (thread statics) and a thread's first Monitor.Wait (it
        // allocates) count from now, not in whichever gated window this worker first gets a job: jobs scheduled now and then
        // (texture streaming's reads) reach some workers long after the others.
        // Reported relative to the end of that start-up, so a thread the OS starts late, inside a gated window, adds nothing
        // there either; a restarted worker (WorkerCount raised again) continues its index's total.
        RunChunks(new Job(-1) { Chunk = s_warmUp, Chunks = 1 }, index);
        lock (_lock)
            Monitor.Wait(_lock, 0);
        var baseline = GC.GetAllocatedBytesForCurrentThread() - Volatile.Read(ref _workerAllocated[index]);
        lock (_lock)
        {
            while (true)
            {
                Job? job = null;
                while (!_disposed && index <= _workerCount && (job = ReadyLocked()) is null)
                    Monitor.Wait(_lock);
                if (_disposed || index > _workerCount)
                {
                    _alive[index] = false;
                    break;
                }

                job!.Users++;
                Monitor.Exit(_lock);
                try
                {
                    RunChunks(job, index);
                }
                finally
                {
                    Volatile.Write(ref _workerAllocated[index], GC.GetAllocatedBytesForCurrentThread() - baseline);
                    Monitor.Enter(_lock);
                    LeaveLocked(job);
                }
            }
        }

        Profiler.SetThreadName(null);
    }

    private static readonly IJobChunk s_warmUp = new WarmUp();

    private sealed class WarmUp : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
        }
    }

    private sealed class Job(int slot)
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
        public volatile bool Done;
        public Job? Dependency;
        public int DependencyGeneration;
    }
}
