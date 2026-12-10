using System.Diagnostics;

namespace MainframeEngine.Tests.Core;

// Render on demand (docs/design/engine-lifecycle.md#render-on-demand): the loop's scheduling decision, with a test clock.
public class FrameRequestsTests
{
    private long _now = 1_000_000;

    private FrameRequests Create(bool onDemand = true) => new(() => Interlocked.Read(ref _now)) { OnDemand = onDemand };

    private void Advance(double seconds) => Interlocked.Add(ref _now, (long)(seconds * Stopwatch.Frequency));

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

    // The engine's loop after a frame: due, or about to wait (requests from now on wake it) with this timeout.
    private static bool DueAfterFrame(FrameRequests frames, out long timeout)
    {
        if (frames.IsDue(out timeout))
            return true;
        frames.BeginWait();
        var due = frames.IsDue(out timeout);
        frames.EndWait();
        return due;
    }

    [Fact]
    public void OffIsAlwaysDue()
    {
        var frames = Create(onDemand: false);
        frames.BeginFrame();
        Assert.True(frames.IsDue(out _));
        frames.RequestIn(TimeSpan.FromSeconds(5));
        frames.BeginFrame();
        Assert.True(frames.IsDue(out _));
    }

    [Fact]
    public void NothingRequestedWaitsForever()
    {
        var frames = Create();
        frames.BeginFrame();
        Assert.False(DueAfterFrame(frames, out var timeout));
        Assert.Equal(-1, timeout);
    }

    [Fact]
    public void RequestGivesOneFrame()
    {
        var frames = Create();
        frames.BeginFrame();
        frames.Request();
        Assert.True(DueAfterFrame(frames, out _));
        frames.BeginFrame();
        Assert.False(DueAfterFrame(frames, out _));
    }

    [Fact]
    public void ARequestDuringTheFrameGivesTheNextOne()
    {
        // The UI or a node asks while the frame runs (after BeginFrame took the earlier requests).
        var frames = Create();
        frames.Request();
        frames.BeginFrame();
        frames.Request();
        Assert.True(DueAfterFrame(frames, out _));
    }

    [Fact]
    public void RequestForKeepsFramesUntilTheDeadline()
    {
        var frames = Create();
        frames.RequestFor(TimeSpan.FromSeconds(2));
        Advance(1);
        frames.BeginFrame();
        Assert.True(DueAfterFrame(frames, out _));
        Advance(1.1);
        frames.BeginFrame();
        Assert.False(DueAfterFrame(frames, out var timeout));
        Assert.Equal(-1, timeout);
    }

    [Fact]
    public void LaterDeadlineWins()
    {
        var frames = Create();
        frames.RequestFor(TimeSpan.FromSeconds(2));
        frames.RequestFor(TimeSpan.FromSeconds(0.5));
        Advance(1.5);
        frames.BeginFrame();
        Assert.True(DueAfterFrame(frames, out _));
    }

    [Fact]
    public void RequestInWaitsUntilTheEarliestTime()
    {
        var frames = Create();
        frames.BeginFrame();
        frames.RequestIn(TimeSpan.FromSeconds(2));
        frames.RequestIn(TimeSpan.FromSeconds(0.5));
        Assert.False(DueAfterFrame(frames, out var timeout));
        Assert.Equal(0.5, Seconds(timeout), 6);

        Advance(0.5);
        Assert.True(DueAfterFrame(frames, out _));
        frames.BeginFrame(); // answers the 0.5 s request; the 2 s one was replaced by it (earliest wins)
        Assert.False(DueAfterFrame(frames, out timeout));
        Assert.Equal(-1, timeout);
    }

    [Fact]
    public void RequestInZeroIsTheNextFrame()
    {
        var frames = Create();
        frames.BeginFrame();
        frames.RequestIn(TimeSpan.Zero);
        Assert.True(DueAfterFrame(frames, out _));
    }

    [Fact]
    public void WakesAreCoalesced()
    {
        var frames = Create();
        var wakes = 0;
        frames.Wake = () => Interlocked.Increment(ref wakes);
        frames.BeginFrame();

        // Awake (inside a frame): requests never push a wake.
        frames.Request();
        Assert.Equal(0, wakes);

        frames.BeginFrame();
        Assert.False(frames.IsDue(out _));
        frames.BeginWait();
        Parallel.For(0, 1000, _ => frames.Request());
        Assert.Equal(1, wakes);
        frames.EndWait();

        frames.BeginFrame();
        frames.BeginWait();
        frames.Request();
        Assert.Equal(2, wakes); // the next wait wakes again
        frames.EndWait();
    }

    [Fact]
    public void ARequestFromAnotherThreadIsNeverLost()
    {
        // The loop's order (BeginWait, check, wait) means a request either is seen by the check or wakes the wait.
        var frames = Create();
        var wakes = 0;
        frames.Wake = () => Interlocked.Increment(ref wakes);
        for (var i = 0; i < 500; i++)
        {
            frames.BeginFrame();
            var before = Volatile.Read(ref wakes);
            var worker = new Thread(frames.Request);
            worker.Start();
            var seen = frames.IsDue(out _);
            if (!seen)
            {
                frames.BeginWait();
                seen = frames.IsDue(out _);
                worker.Join();
                seen |= Volatile.Read(ref wakes) > before; // the wait would have been woken
                frames.EndWait();
            }

            worker.Join();
            Assert.True(seen);
        }
    }

    [Fact]
    public void SwitchingOffWakesTheLoop()
    {
        var frames = Create();
        var wakes = 0;
        frames.Wake = () => wakes++;
        frames.BeginFrame();
        frames.BeginWait();
        frames.OnDemand = false;
        Assert.Equal(1, wakes);
        Assert.True(frames.IsDue(out _));
    }

    [Fact]
    public void OpenEndedWaitIsDiscarded()
    {
        // 3 s idle with nothing scheduled, then 16 ms of work: the tree ticks 16 ms (idle is a pause, no catch-up).
        Assert.Equal(0.016, FrameRequests.DeltaAfterWait(3.016, 3.0), 9);
        Assert.Equal(0.0, FrameRequests.DeltaAfterWait(1.0, 1.5)); // never negative
    }

    [Fact]
    public void ScheduledWaitCounts()
    {
        // A wait toward a RequestIn time is not discarded: the UI clock needs it (the tree clamps it for physics).
        Assert.Equal(0.5, FrameRequests.DeltaAfterWait(0.5, 0.0));
    }
}
