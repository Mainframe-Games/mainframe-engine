using System.Diagnostics;
using System.Reflection;
using MainframeEngine.Tests.Profiling;

namespace MainframeEngine.Tests.JobSystem;

/// <summary>
/// The job system (#242, docs/engine/jobs.md): chunks, dependencies, completion on the caller, failures, handles, the
/// thread index and the allocation gate. Each test runs a private <see cref="JobScheduler"/>.
/// </summary>
public sealed class JobSchedulerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void RunCoversEveryChunkOnce()
    {
        using var jobs = new JobScheduler(3, "Test job worker");
        var counts = new int[1000];
        jobs.Schedule(counts.Length, c => Interlocked.Increment(ref counts[c]), default, default).Complete();
        Assert.All(counts, count => Assert.Equal(1, count));
    }

    [Fact]
    public void ZeroWorkersRunOnTheCompletingThread()
    {
        using var jobs = new JobScheduler(0, "Test job worker");
        var job = new Recorder(64, jobs.ThreadSlots);
        var handle = jobs.Schedule(64, job, default, default);
        Thread.Sleep(20);
        Assert.Equal(0, job.Ran);
        Assert.False(handle.IsCompleted);

        handle.Complete();
        Assert.True(handle.IsCompleted);
        Assert.Equal(64, job.Ran);
        Assert.All(job.ManagedThreads, id => Assert.Equal(Environment.CurrentManagedThreadId, id));
        Assert.All(job.Indices, index => Assert.Equal(0, index));
    }

    [Fact]
    public void DependentStartsAfterItsDependency()
    {
        using var jobs = new JobScheduler(4, "Test job worker");
        for (var round = 0; round < 20; round++)
        {
            var finished = 0;
            var early = 0;
            var first = jobs.Schedule(32, _ =>
            {
                Thread.SpinWait(2000);
                Interlocked.Increment(ref finished);
            }, default, default);
            var second = jobs.Schedule(32, _ =>
            {
                if (Volatile.Read(ref finished) != 32)
                    Interlocked.Increment(ref early);
            }, first, default);
            second.Complete();
            Assert.Equal(0, early);
            Assert.True(first.IsCompleted);
        }
    }

    [Fact]
    public void CompleteWaitsForTheWholeChain()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        var ran = new int[3];
        var a = jobs.Schedule(16, _ => { Thread.SpinWait(500); Interlocked.Increment(ref ran[0]); }, default, default);
        var b = jobs.Schedule(16, _ => Interlocked.Increment(ref ran[1]), a, default);
        var c = jobs.Schedule(16, _ => Interlocked.Increment(ref ran[2]), b, default);
        c.Complete();
        Assert.Equal([16, 16, 16], ran);
        Assert.True(a.IsCompleted && b.IsCompleted && c.IsCompleted);
    }

    [Fact]
    public void ScheduleRunsWhileTheCallerWorks()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        var job = new Recorder(8, jobs.ThreadSlots);
        var handle = jobs.Schedule(8, job, default, default);
        var watch = Stopwatch.StartNew();
        while (!handle.IsCompleted && watch.Elapsed < Timeout)
            Thread.Sleep(1); // the caller does other work and never helps
        Assert.True(handle.IsCompleted, "The workers did not run the job while the caller waited.");
        Assert.Equal(8, job.Ran);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, job.ManagedThreads);
        handle.Complete();
    }

    [Fact]
    public void ScheduleAndCompleteAllocateNothing()
    {
        using var jobs = new JobScheduler(3, "Test job worker");
        var data = new float[64 * 1024];
        var chain = new Chain(jobs, data);
        chain.Rounds(200); // warm-up: the slot table, the workers, the JIT
        var rounds = 200;

        long caller = long.MaxValue, workers = long.MaxValue;
        for (var attempt = 0; attempt < AllocationGate.MaxWindows && (caller != 0 || workers != 0); attempt++)
        {
            var workersBefore = jobs.WorkerAllocatedBytes;
            caller = Math.Min(caller, AllocationGate.SmallestWindow(() =>
            {
                chain.Rounds(100);
                rounds += 100; // the gate may need more than one window
            }));
            workers = Math.Min(workers, jobs.WorkerAllocatedBytes - workersBefore);
        }

        Assert.Equal(0, caller);
        Assert.Equal(0, workers);
        Assert.Equal(rounds * 3f, data[12345]); // every round added 1 three times
    }

    [Fact]
    public void AWorkersFirstJobAllocatesNothing()
    {
        // Jobs scheduled now and then (texture streaming's reads) reach some workers long after the others; a worker's first
        // job must not show its start-up bytes in that window.
        // A scenario of its own each time: under load the runtime's counter is off by up to 8 KB a thread, and there are eight.
        Assert.Equal(0, AllocationGate.SmallestScenario(static () =>
        {
            using var jobs = new JobScheduler(8, "Test job worker");
            var job = new Noop();
            jobs.Schedule(1, job, default, default).Complete(); // starts the workers; the caller may run the chunk itself
            Thread.Sleep(200); // the threads start: their start-up bytes are reported before the window
            var before = jobs.WorkerAllocatedBytes;
            for (var round = 0; round < 40; round++)
            {
                var handle = jobs.Schedule(16, job, default, default);
                Thread.Sleep(1); // the caller waits, so every worker gets chunks
                handle.Complete();
            }

            var all = jobs.Schedule(32, new Nap(), default, default);
            while (!all.IsCompleted)
                Thread.Sleep(1); // chunks long enough for every worker to wake and take one
            all.Complete();
            return jobs.WorkerAllocatedBytes - before;
        }));
    }

    [Fact]
    public void ACallersFirstBlockingCompleteAllocatesNothing()
    {
        // A caller blocks only when a worker is slow (a 300 ms frame in CI): its first Monitor.Wait allocated there.
        Assert.Equal(0, AllocationGate.SmallestScenario(static () =>
        {
            long allocated = -1;
            var caller = new Thread(() => // a fresh thread: the test runner's may have waited before
            {
                using var jobs = new JobScheduler(0, "Test job worker");
                jobs.Schedule(1, new Noop(), default, default).Complete(); // a first complete that runs the chunk, no block
                jobs.WorkerCount = 1;
                var warm = jobs.Schedule(1, new Noop(), default, default); // starts the worker
                while (!warm.IsCompleted)
                    Thread.Yield();
                warm.Complete();
                Thread.Sleep(200); // the worker's start-up bytes are reported before the window

                var slow = new Slow();
                var handle = jobs.Schedule(1, slow, default, default);
                while (!Volatile.Read(ref slow.Started))
                    Thread.Yield();
                var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a thread's first block happens once
                handle.Complete(); // the worker has the only chunk: the caller blocks
                allocated = GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
            });
            caller.Start();
            Assert.True(caller.Join(Timeout));
            return allocated;
        }));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 120)] // what is warmed: should this change, WarmLock may go
    public void AWarmedLocksFirstBlockedEntryAllocatesNothing(bool isWarm, long expected)
    {
        // The profiler's lock, which the main thread and the render lane share, is one per process: it is warmed with this.
        Assert.Equal(expected, AllocationGate.SmallestScenario(() =>
        {
            var gate = new Lock();
            if (isWarm)
                JobScheduler.WarmLock(gate);
            long allocated = -1;
            using var held = new ManualResetEvent(false);
            var blocked = new Thread(() =>
            {
                held.WaitOne();
                var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a lock's first blocked entry happens once
                lock (gate)
                    allocated = GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
            });
            blocked.Start();
            lock (gate)
            {
                held.Set();
                Thread.Sleep(50);
            }

            blocked.Join();
            return allocated;
        }));
    }

    [Fact]
    public void TheFirstBlockedEntryToTheLockAllocatesNothing()
    {
        // A lock's first blocked Enter allocates its wait event (120 B), on whichever thread and frame it comes in.
        // Each scenario has a scheduler of its own, so every run is that lock's first blocked entry.
        var cancel = TestContext.Current.CancellationToken;
        Assert.Equal(0, AllocationGate.SmallestScenario(() =>
        {
            using var jobs = new JobScheduler(1, "Test job worker");
            var started = jobs.Schedule(1, new Noop(), default, default); // starts the worker, which runs the chunk
            while (!started.IsCompleted)
                Thread.Yield();
            Thread.Sleep(50); // the worker is back asleep
            var gate = typeof(JobScheduler).GetField("_lock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(jobs)!;
            using var holding = new ManualResetEventSlim();
            var holder = new Thread(() =>
            {
                lock (gate)
                {
                    holding.Set();
                    Thread.Sleep(100); // long enough that the entry below stops spinning and blocks
                }
            });
            holder.Start();
            holding.Wait(Timeout, cancel);
            var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a lock's first blocked entry happens once
            lock (gate)
            {
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
            Assert.True(holder.Join(Timeout));
            return allocated;
        }));
    }

    private sealed class Slow : IJobChunk
    {
        public bool Started;

        public void Execute(int chunk, int thread)
        {
            Volatile.Write(ref Started, true);
            Thread.Sleep(50);
        }
    }

    private sealed class Nap : IJobChunk
    {
        public void Execute(int chunk, int thread) => Thread.Sleep(5);
    }

    private sealed class Noop : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
        }
    }

    [Fact]
    public void ThreadIndexIsExclusive()
    {
        using var jobs = new JobScheduler(4, "Test job worker");
        var job = new ExclusiveIndex(jobs.ThreadSlots);
        var handles = new JobHandle[8];
        for (var i = 0; i < handles.Length; i++)
            handles[i] = jobs.Schedule(500, job, default, default);

        // Two non-worker threads complete at once: only one of them may run as index 0.
        var other = new Thread(() =>
        {
            for (var i = 0; i < handles.Length; i += 2)
                handles[i].Complete();
        });
        other.Start();
        for (var i = 1; i < handles.Length; i += 2)
            handles[i].Complete();
        other.Join();

        Assert.Equal(0, job.Overlaps);
        Assert.Equal(0, job.OutOfRange);
        Assert.Equal(8 * 500, job.Ran);
    }

    [Fact]
    public void TwoCompletersShareIndexZeroSafely()
    {
        using var jobs = new JobScheduler(0, "Test job worker");
        var job = new ExclusiveIndex(jobs.ThreadSlots);
        var handle = jobs.Schedule(2000, job, default, default);
        var other = new Thread(handle.Complete);
        other.Start();
        handle.Complete();
        Assert.True(other.Join(Timeout));
        Assert.Equal(0, job.Overlaps);
        Assert.Equal(2000, job.Ran);
    }

    [Fact]
    public void FaultSkipsDependentsAndRethrows()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        var dependentRan = 0;
        var failing = jobs.Schedule(16, c =>
        {
            if (c == 3)
                throw new InvalidOperationException("boom");
        }, default, default);
        var dependent = jobs.Schedule(4, _ => Interlocked.Increment(ref dependentRan), failing, default);
        var after = jobs.Schedule(4, _ => Interlocked.Increment(ref dependentRan), dependent, default);

        Assert.Equal("boom", Assert.Throws<InvalidOperationException>(after.Complete).Message);
        Assert.Equal("boom", Assert.Throws<InvalidOperationException>(dependent.Complete).Message);
        Assert.Equal("boom", Assert.Throws<InvalidOperationException>(failing.Complete).Message);
        Assert.Equal(0, dependentRan);

        failing.Complete(); // observed once: the slot was reused, the handle reads as completed
        Assert.True(failing.IsCompleted);
        Assert.Equal(0, jobs.ActiveCount);
    }

    [Fact]
    public void StaleHandleIsCompleted()
    {
        using var jobs = new JobScheduler(0, "Test job worker");
        var old = jobs.Schedule(1, static _ => { }, default, default);
        old.Complete();
        var reused = jobs.Schedule(1, static _ => { }, default, default);

        Assert.Equal(old.Slot, reused.Slot);
        Assert.True(old.IsCompleted);
        Assert.False(reused.IsCompleted);
        old.Complete(); // returns at once: it does not run (or wait for) the slot's new job
        Assert.False(reused.IsCompleted);
        reused.Complete();
    }

    [Fact]
    public void WorkersCannotScheduleOrComplete()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        using var idle = new JobScheduler(0, "Test job worker");
        var pending = idle.Schedule(1, static _ => { }, default, default); // never runs until completed below
        var refused = 0;
        jobs.Schedule(8, _ =>
        {
            try
            {
                jobs.Schedule(1, static _ => { }, default, default);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref refused);
            }

            try
            {
                pending.Complete();
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref refused);
            }
        }, default, default).Complete();
        Assert.Equal(16, refused);
        Assert.False(pending.IsCompleted);
        pending.Complete();
    }

    [Fact]
    public void WorkerCountChangeCompletesFirst()
    {
        using var jobs = new JobScheduler(3, "Test job worker");
        var slow = jobs.Schedule(20, _ => Thread.Sleep(2), default, default);
        jobs.WorkerCount = 1;
        Assert.True(slow.IsCompleted);
        Assert.Equal(3, jobs.ThreadSlots);

        var job = new Recorder(200, 4);
        for (var round = 0; round < 10; round++)
            jobs.Schedule(20, job, default, default).Complete();
        Assert.All(job.Indices, index => Assert.InRange(index, 0, 1));
    }

    [Fact]
    public void ZeroChunksReturnsTheDependency()
    {
        using var jobs = new JobScheduler(1, "Test job worker");
        Assert.Equal(default, jobs.Schedule(0, static _ => { }, default, default));
        var first = jobs.Schedule(4, static _ => { }, default, default);
        Assert.Equal(first, jobs.Schedule(0, static _ => { }, first, default));
        first.Complete();
    }

    /// <summary>Records the managed thread and index of each chunk.</summary>
    private sealed class Recorder(int chunks, int slots) : IJobChunk
    {
        private int _ran;
        private readonly int[] _threads = new int[chunks * 16];
        private readonly int[] _indices = new int[chunks * 16];

        public int Ran => Volatile.Read(ref _ran);

        public IEnumerable<int> ManagedThreads => _threads.Take(Math.Min(Ran, _threads.Length));

        public IEnumerable<int> Indices => _indices.Take(Math.Min(Ran, _indices.Length));

        public void Execute(int chunk, int thread)
        {
            Assert.InRange(thread, 0, slots - 1);
            var i = Interlocked.Increment(ref _ran) - 1;
            if (i < _threads.Length)
            {
                _threads[i] = Environment.CurrentManagedThreadId;
                _indices[i] = thread;
            }

            Thread.SpinWait(200);
        }
    }

    /// <summary>Counts chunks that ran on an index another thread was using at the same time.</summary>
    private sealed class ExclusiveIndex(int slots) : IJobChunk
    {
        private readonly int[] _inUse = new int[slots];
        public int Overlaps;
        public int OutOfRange;
        public int Ran;

        public void Execute(int chunk, int thread)
        {
            if ((uint)thread >= (uint)_inUse.Length)
            {
                Interlocked.Increment(ref OutOfRange);
                return;
            }

            if (Interlocked.Exchange(ref _inUse[thread], 1) != 0)
                Interlocked.Increment(ref Overlaps);
            Thread.SpinWait(50);
            Volatile.Write(ref _inUse[thread], 0);
            Interlocked.Increment(ref Ran);
        }
    }

    /// <summary>A three-job chain over an array with cached bodies (method groups made once): the Crowd's pattern.</summary>
    private sealed class Chain
    {
        private const int ChunkSize = 1024;
        private readonly JobScheduler _jobs;
        private readonly float[] _data;
        private readonly Action<int> _add;
        private readonly IJobChunk _addIndexed;

        public Chain(JobScheduler jobs, float[] data)
        {
            _jobs = jobs;
            _data = data;
            _add = Add;
            _addIndexed = new Indexed(data);
        }

        private int Chunks => _data.Length / ChunkSize;

        public void Rounds(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var first = _jobs.Schedule(Chunks, _add, default, default);
                var second = _jobs.Schedule(Chunks, _addIndexed, first, default);
                _jobs.Schedule(Chunks, _add, second, default).Complete();
            }
        }

        private void Add(int chunk)
        {
            foreach (ref var value in _data.AsSpan(chunk * ChunkSize, ChunkSize))
                value += 1f;
        }

        private sealed class Indexed(float[] data) : IJobChunk
        {
            public void Execute(int chunk, int thread)
            {
                foreach (ref var value in data.AsSpan(chunk * ChunkSize, ChunkSize))
                    value += 1f;
            }
        }
    }
}

/// <summary>Job zones in the profiler: one per thread that ran a job's chunks, and the completing thread's wait.</summary>
[Collection(nameof(SerialProfiler))]
public sealed class JobProfilerTests : IDisposable
{
    private static readonly ProfilerMarker Simulate = new("Test: simulate", ProfilerCategory.Game, ProfilerMarkerKind.Cpu, "", 0);

    public JobProfilerTests() => Profiler.ResetForTests();

    public void Dispose() => Profiler.ResetForTests();

    [Fact]
    public void JobsRecordZonesPerThread()
    {
        using var jobs = new JobScheduler(2, "Profiled job worker");
        jobs.Schedule(4, static _ => { }, default, default).Complete(); // workers started and named, before recording
        var token = Profiler.Acquire();
        try
        {

            Profiler.BeginFrame();
            jobs.Schedule(64, static _ => Thread.SpinWait(20_000), default, Simulate).Complete();
            Profiler.EndFrame(1f, 0f);

            Assert.True(Profiler.Snapshot.TryGetNewest(out var frame));
            var events = Profiler.Snapshot.GetEvents(frame);
            var zonesPerThread = new Dictionary<byte, int>();
            var waits = 0;
            for (var i = 0; i < events.Length; i++)
            {
                var e = events[i];
                if (e.Marker == Simulate.Id)
                    zonesPerThread[e.Thread] = zonesPerThread.GetValueOrDefault(e.Thread) + 1;
                else if (e.Marker == JobMarkers.Wait.Id && e.Thread == 0)
                    waits++;
            }

            Assert.Equal(1, waits);
            Assert.Contains(zonesPerThread.Keys, thread => thread != 0);
            Assert.All(zonesPerThread.Values, count => Assert.Equal(1, count));
            Assert.All(zonesPerThread.Keys.Where(t => t != 0),
                thread => Assert.StartsWith("Profiled job worker", Profiler.Snapshot.GetThreadName(thread)));
        }
        finally
        {
            Profiler.Release(token);
        }
    }
}
