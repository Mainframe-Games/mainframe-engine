using System.Diagnostics;
using System.Text;

namespace MainframeEngine.Tests.Rendering;

/// <summary>The thread that records a frame beside the next update (ADR 0437). What it records is up to the render tests.</summary>
[Collection(nameof(Physics.SerialAllocationGates))] // one frame is in work per process
public class RenderLaneTests
{
    [Fact]
    public void JoinWaitsForTheFrameInWork()
    {
        using var gate = new ManualResetEventSlim();
        var recorded = 0;
        using var lane = new RenderLane(() =>
        {
            gate.Wait();
            RenderLane.Join(); // no wait for itself
            Assert.True(RenderLane.IsCurrent);
            recorded++;
        });

        lane.Start();
        Assert.True(RenderLane.IsRecording);
        gate.Set();
        RenderLane.Join();
        Assert.Equal(1, recorded);
        Assert.False(RenderLane.IsRecording);
        Assert.False(RenderLane.IsCurrent);

        lane.Start();
        lane.Finish();
        Assert.Equal(2, recorded);
    }

    [Fact]
    public void NoFrameIsTakenForTheOneBefore()
    {
        var recorded = 0;
        using var lane = new RenderLane(() => recorded++);
        for (var frame = 1; frame <= 50_000; frame++)
        {
            lane.Start();
            if (frame % 3 != 0) // else it is over by the time it is asked for, most often
                RenderLane.Join();
            lane.Finish();
            Assert.Equal(frame, recorded);
        }
    }

    [Fact]
    public void AThreadOfNobodysDoesNotWait()
    {
        using var gate = new ManualResetEventSlim();
        using var lane = new RenderLane(gate.Wait);
        lane.Start();

        var other = new Thread(RenderLane.Join);
        other.Start();
        Assert.True(other.Join(TimeSpan.FromSeconds(30)));
        Assert.True(RenderLane.IsRecording);

        gate.Set();
        lane.Finish();
    }

    [Fact]
    public void WhatARecordingFailsWithIsThrownOnTheMainThread()
    {
        var fails = true;
        using var lane = new RenderLane(() =>
        {
            if (fails)
                throw new InvalidOperationException("lost");
        });

        lane.Start();
        RenderLane.Join(); // says nothing: it is called from anywhere
        Assert.Equal("lost", Assert.Throws<InvalidOperationException>(lane.Finish).Message);

        fails = false;
        lane.Start();
        lane.Finish();
    }

    [Fact]
    public void JobsOfTheLaneRunBesideThoseOfTheMainThread()
    {
        using var jobs = new JobScheduler(2, "Test worker");
        var onLane = new int[64];
        var onMain = new int[64];
        var laneJob = new CountingJob(jobs.ThreadSlots, onLane);
        var mainJob = new CountingJob(jobs.ThreadSlots, onMain);
        using var lane = new RenderLane(() => jobs.Schedule(onLane.Length, laneJob, default, default).Complete());
        const int frames = 5_000; // enough that a signal of one frame taken for the next shows
        for (var frame = 0; frame < frames; frame++)
        {
            lane.Start();
            jobs.Schedule(onMain.Length, mainJob, default, default).Complete();
            lane.Finish();
        }

        Assert.All(onLane, static n => Assert.Equal(frames, n));
        Assert.All(onMain, static n => Assert.Equal(frames, n));
        Assert.False(laneJob.IsShared || mainJob.IsShared, "two threads had one index");
    }

    // Counts its chunks, and notes when two threads have one index at a time.
    private sealed class CountingJob(int slots, int[] counts) : IJobChunk
    {
        private readonly int[] _inUse = new int[slots];

        public volatile bool IsShared;

        public void Execute(int chunk, int thread)
        {
            if (Interlocked.Increment(ref _inUse[thread]) != 1)
                IsShared = true;
            Interlocked.Increment(ref counts[chunk]);
            Interlocked.Decrement(ref _inUse[thread]);
        }
    }

    [Theory]
    [InlineData(10, 4, 0, 5.5)] // records for 10 ms, the update needs 4 to its first join
    [InlineData(10, 4, 3, 2.5)]
    [InlineData(4, 10, 0, -6.5)] // the update is the slower one: no wait
    public void TheWaitGoesBeforeTheInput(double recording, double lead, double elapsed, double expected)
    {
        long Ticks(double ms) => (long)(ms * 10_000);
        long[] recordings = [Ticks(recording + 3), Ticks(recording)]; // the shortest
        long[] leads = [Ticks(lead), Ticks(lead / 2)]; // the longest
        Assert.Equal(Ticks(expected), RenderLane.PaceTicks(recordings, leads, Ticks(elapsed), 10_000_000));
    }

    [Fact]
    public void TheLanesFirstWaitForAJobAllocatesNothing()
    {
        // A recording waits only when a worker is slow, and a thread's first Monitor.Wait allocates.
        Assert.Equal(0, AllocationGate.SmallestScenario(static () =>
        {
            var started = false;
            var job = default(JobHandle);
            Action<int> slow = _ =>
            {
                Volatile.Write(ref started, true);
                Thread.Sleep(50);
            };
            using var lane = new RenderLane(() => job.Complete());
            for (var i = 0; i < 2; i++) // the first is done before the lane asks, so that it does not wait
            {
                started = false;
                job = Jobs.Schedule(1, slow);
                while (!(i == 0 ? job.IsCompleted : Volatile.Read(ref started)))
                    Thread.Yield();
                var before = RenderLane.AllocatedBytes;
                lane.Start();
                lane.Finish();
                if (i == 1)
                    return RenderLane.AllocatedBytes - before;
            }

            return -1;
        }));
    }

    [Fact]
    public void AFrameAllocatesNothing()
    {
        using var lane = new RenderLane(static () => { });
        for (var i = 0; i < 50; i++)
            Frame(lane);

        Assert.Equal(0, AllocationGate.SmallestWindow(Window, elsewhere: static () => RenderLane.AllocatedBytes));

        void Window()
        {
            for (var i = 0; i < 200; i++)
                Frame(lane);
        }
    }

    private static void Frame(RenderLane lane)
    {
        lane.Pace();
        lane.Start();
        RenderLane.Join();
        lane.Finish();
    }

    [Fact]
    public void TheProjectSettingIsKept()
    {
        Assert.False(new ProjectSettings().Rendering.PipelinedFrames);
        Assert.DoesNotContain("pipelinedFrames", Encoding.UTF8.GetString(new ProjectSettings().ToJson()), StringComparison.Ordinal);

        var settings = new ProjectSettings();
        settings.Rendering.PipelinedFrames = true;
        Assert.True(ProjectSettings.Parse(settings.ToJson(), "test").Rendering.PipelinedFrames);
    }
}
