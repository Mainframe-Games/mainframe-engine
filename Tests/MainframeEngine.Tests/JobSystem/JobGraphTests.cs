namespace MainframeEngine.Tests.JobSystem;

/// <summary>
/// Jobs v2 (issue #439, docs/engine/jobs.md): fan-in handles, the two lanes and fixed graphs. Each test runs a private
/// <see cref="JobScheduler"/>.
/// </summary>
public sealed class JobGraphTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void ACombinedHandleWaitsForAll(int workers)
    {
        using var jobs = new JobScheduler(workers, "Test job worker");
        for (var round = 0; round < 50; round++)
        {
            var finished = 0;
            var early = 0;
            var handles = new JobHandle[5];
            for (var i = 0; i < handles.Length; i++)
            {
                handles[i] = jobs.Schedule(4, _ =>
                {
                    Thread.SpinWait(300);
                    Interlocked.Increment(ref finished);
                }, default, default);
            }

            var after = jobs.Schedule(8, _ =>
            {
                if (Volatile.Read(ref finished) != 20)
                    Interlocked.Increment(ref early);
            }, JobHandle.Combine(handles), default);
            after.Complete();

            Assert.Equal(0, early);
            Assert.All(handles, handle => Assert.True(handle.IsCompleted));
            Assert.Equal(0, jobs.ActiveCount);
        }
    }

    [Fact]
    public void CombiningFinishedHandlesIsFinished()
    {
        using var jobs = new JobScheduler(0, "Test job worker");
        var done = jobs.Schedule(1, static _ => { }, default, default);
        done.Complete();
        Assert.Equal(default, JobHandle.Combine());
        Assert.Equal(default, JobHandle.Combine(done, default));

        var running = jobs.Schedule(1, static _ => { }, default, default);
        Assert.Equal(running, JobHandle.Combine(done, running));
        running.Complete();

        using var other = new JobScheduler(0, "Other job worker");
        Assert.Throws<ArgumentException>(() =>
            JobHandle.Combine(jobs.Schedule(1, static _ => { }, default, default), other.Schedule(1, static _ => { }, default, default)));
    }

    [Fact]
    public void AFailureReachesTheCombinedHandleOnlyWhenAllHaveStopped()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        using var release = new ManualResetEventSlim();
        using var failed = new ManualResetEventSlim();
        var slowDone = false;
        var ran = false;
        var slow = jobs.Schedule(1, _ =>
        {
            release.Wait(Timeout, TestContext.Current.CancellationToken);
            Volatile.Write(ref slowDone, true);
        }, default, default);
        var broken = jobs.Schedule(1, _ =>
        {
            failed.Set();
            throw new FormatException("broken job");
        }, default, default);
        var after = jobs.Schedule(1, _ => ran = true, JobHandle.Combine(slow, broken), default);

        Assert.True(failed.Wait(Timeout, TestContext.Current.CancellationToken));
        SpinWait.SpinUntil(() => broken.IsCompleted, Timeout);
        Assert.False(after.IsCompleted); // the slow one still runs
        release.Set();

        Assert.Throws<FormatException>(after.Complete);
        Assert.True(Volatile.Read(ref slowDone));
        Assert.False(ran);
        Assert.Throws<FormatException>(broken.Complete);
        jobs.CompleteAll();
        Assert.Equal(0, jobs.ActiveCount);
    }

    [Fact]
    public void WorkersTakeFrameJobsBeforeBackgroundJobs()
    {
        using var jobs = new JobScheduler(1, "Test job worker");
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var order = new List<string>();
        void Note(string what)
        {
            lock (order)
                order.Add(what);
        }

        // The only worker is inside the first chunk of a background job when the frame job arrives: it runs the frame
        // job next, then the rest of the background chunks.
        var background = jobs.Schedule(4, chunk =>
        {
            Note("background");
            if (chunk != 0)
                return;
            started.Set();
            release.Wait(Timeout, TestContext.Current.CancellationToken);
        }, default, default, JobLane.Background);
        Assert.True(started.Wait(Timeout, TestContext.Current.CancellationToken));
        var later = jobs.Schedule(1, _ => Note("later background"), default, default, JobLane.Background);
        var frame = jobs.Schedule(2, _ => Note("frame"), default, default);
        release.Set();

        Assert.True(SpinWait.SpinUntil(() => frame.IsCompleted && background.IsCompleted && later.IsCompleted, Timeout));
        Assert.Equal(["background", "frame", "frame", "background", "background", "background", "later background"], order);
    }

    [Fact]
    public void AFrameJobWaitingOnBackgroundWorkDoesNotStopIt()
    {
        using var jobs = new JobScheduler(1, "Test job worker");
        var ran = 0;
        var background = jobs.Schedule(16, _ => Interlocked.Increment(ref ran), default, default, JobLane.Background);
        var frame = jobs.Schedule(1, _ => Interlocked.Increment(ref ran), background, default);

        Assert.True(SpinWait.SpinUntil(() => frame.IsCompleted, Timeout));
        Assert.Equal(17, ran);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(9)]
    public void AGraphRunsEveryNodeAfterTheOnesItWaitsFor(int workers)
    {
        using var jobs = new JobScheduler(workers, "Test job worker");
        var random = new Random(439);
        var nodes = new JobGraph.Node[40];
        var bodies = new Stamp[40];
        var clock = new int[1];
        for (var i = 0; i < nodes.Length; i++)
        {
            var after = Enumerable.Range(0, i).Where(_ => random.Next(6) == 0).ToArray();
            bodies[i] = new Stamp(clock);
            nodes[i] = new JobGraph.Node(bodies[i], after, default);
        }

        var graph = new JobGraph(nodes);
        for (var run = 0; run < 100; run++)
        {
            for (var i = 0; i < nodes.Length; i++)
            {
                graph.SetChunks(i, i % 7 == 3 ? 0 : 1 + (i + run) % 5);
                bodies[i].Reset();
            }

            Assert.Null(graph.Run(jobs));
            for (var i = 0; i < nodes.Length; i++)
            {
                Assert.Equal(i % 7 == 3 ? 0 : 1 + (i + run) % 5, bodies[i].Ran);
                foreach (var after in nodes[i].After)
                {
                    if (bodies[i].Ran > 0 && bodies[after].Ran > 0)
                        Assert.True(bodies[after].Last < bodies[i].First, $"run {run}: node {i} started before node {after} ended");
                }
            }
        }

        Assert.Equal(0, jobs.ActiveCount);
    }

    [Fact]
    public void AnEmptyNodeStillOrdersItsNeighbours()
    {
        using var jobs = new JobScheduler(3, "Test job worker");
        var clock = new int[1];
        var first = new Stamp(clock);
        var last = new Stamp(clock);
        var graph = new JobGraph([new(first, [], default), new(new Stamp(clock), [0], default), new(last, [1], default)]);
        for (var run = 0; run < 100; run++)
        {
            first.Reset();
            last.Reset();
            graph.SetChunks(0, 8);
            graph.SetChunks(1, 0);
            graph.SetChunks(2, 8);
            Assert.Null(graph.Run(jobs));
            Assert.True(first.Last < last.First);
        }
    }

    [Fact]
    public void AFailedNodeStopsOnlyWhatWaitsForIt()
    {
        using var jobs = new JobScheduler(2, "Test job worker");
        var clock = new int[1];
        var behind = new Stamp(clock);
        var beside = new Stamp(clock);
        var graph = new JobGraph([new(new Broken(), [], default), new(behind, [0], default), new(beside, [], default)]);
        for (var i = 0; i < 3; i++)
            graph.SetChunks(i, 2);

        for (var run = 1; run <= 20; run++)
        {
            Assert.IsType<FormatException>(graph.Run(jobs));
            Assert.Equal(0, behind.Ran);
            Assert.Equal(2 * run, beside.Ran);
        }

        Assert.Equal(0, jobs.ActiveCount);
    }

    [Fact]
    public void ReplayingAGraphAllocatesNothing()
    {
        using var jobs = new JobScheduler(3, "Test job worker");
        var clock = new int[1];
        var nodes = new JobGraph.Node[40];
        for (var i = 0; i < nodes.Length; i++)
            nodes[i] = new JobGraph.Node(new Stamp(clock), i < 4 ? [] : [i - 4, i - 3], default);
        var graph = new JobGraph(nodes);
        for (var i = 0; i < nodes.Length; i++)
            graph.SetChunks(i, 3);

        void Window()
        {
            for (var run = 0; run < 500; run++)
            {
                graph.Run(jobs);
                var a = jobs.Schedule(2, nodes[0].Job, default, default);
                var b = jobs.Schedule(2, nodes[1].Job, default, default, JobLane.Background);
                jobs.Schedule(1, nodes[2].Job, JobHandle.Combine(a, b), default).Complete();
            }
        }

        Window();
        var allocated = AllocationGate.SmallestWindow(Window, elsewhere: () => jobs.WorkerAllocatedBytes);
        Assert.True(allocated == 0, $"{allocated} B over 500 replays of 40 nodes");
    }

    /// <summary>Notes when its first chunk started and its last one ended, on a clock its graph shares.</summary>
    private sealed class Stamp(int[] clock) : IJobChunk
    {
        private int _first = int.MaxValue;
        private int _last;
        private int _ran;

        public int First => _first;

        public int Last => _last;

        public int Ran => _ran;

        public void Reset()
        {
            _first = int.MaxValue;
            _last = 0;
            _ran = 0;
        }

        public void Execute(int chunk, int thread)
        {
            var start = Interlocked.Increment(ref clock[0]);
            Thread.SpinWait(50);
            var end = Interlocked.Increment(ref clock[0]);

            // No lock: the first time two threads meet at one, it allocates 40 B, which the 0-byte test took for the scheduler's.
            for (int seen; start < (seen = Volatile.Read(ref _first)) && Interlocked.CompareExchange(ref _first, start, seen) != seen;)
            {
            }

            for (int seen; end > (seen = Volatile.Read(ref _last)) && Interlocked.CompareExchange(ref _last, end, seen) != seen;)
            {
            }

            Interlocked.Increment(ref _ran);
        }
    }

    private sealed class Broken : IJobChunk
    {
        public void Execute(int chunk, int thread) => throw new FormatException("broken node");
    }
}
