using System.Diagnostics;

namespace MainframeEngine;

/// <summary>
/// Render on demand (<see cref="EngineOptions.RenderOnDemand"/>, <c>docs/design/engine-lifecycle.md#render-on-demand</c>):
/// while <see cref="OnDemand"/> is on, the engine blocks on window events between frames unless something asked for a
/// frame here. Every member is thread-safe and allocation-free; a request from another thread wakes the blocked loop.
/// </summary>
/// <remarks>
/// Every SDL event (input, window resize/expose/focus) produces a frame without a request. While on demand, game time
/// stops during an open-ended wait: the frame after it does not catch up. Nodes' <see cref="Node.OnProcess"/>, timers
/// and tweens run only on frames, so code that needs time to pass asks for frames (<see cref="RequestFor"/>).
/// </remarks>
public sealed class FrameRequests
{
    private const long Never = long.MaxValue;

    private readonly Func<long> _now; // Stopwatch ticks
    private volatile bool _onDemand;
    private int _requested;          // Request() since the last frame began
    private long _continuousUntil;   // RequestFor: frames run while now < this
    private long _nextAt = Never;    // RequestIn: the earliest requested frame time
    private int _awake = 1;          // 0 only while the loop waits (or is about to): a request then wakes it
    private Action? _wake;

    public FrameRequests()
        : this(Stopwatch.GetTimestamp)
    {
    }

    /// <summary>For tests: <paramref name="now"/> returns the time in <see cref="Stopwatch"/> ticks.</summary>
    internal FrameRequests(Func<long> now) => _now = now;

    /// <summary>
    /// Whether the engine renders only on demand. Off (the default for games): every iteration is a frame and requests
    /// change nothing. Switching it off wakes a waiting loop.
    /// </summary>
    public bool OnDemand
    {
        get => _onDemand;
        set
        {
            _onDemand = value;
            if (!value)
                WakeLoop();
        }
    }

    /// <summary>One frame, as soon as possible.</summary>
    public void Request()
    {
        Interlocked.Exchange(ref _requested, 1);
        WakeLoop();
    }

    /// <summary>Frames continuously until <paramref name="duration"/> from now (the latest such deadline wins).</summary>
    public void RequestFor(TimeSpan duration)
    {
        var until = _now() + ToTicks(duration);
        var seen = Volatile.Read(ref _continuousUntil);
        while (until > seen)
        {
            var previous = Interlocked.CompareExchange(ref _continuousUntil, until, seen);
            if (previous == seen)
                break;
            seen = previous;
        }

        WakeLoop();
    }

    /// <summary>One frame no later than <paramref name="delay"/> from now (the earliest such time wins).</summary>
    public void RequestIn(TimeSpan delay)
    {
        if (RequestAt(_now() + ToTicks(delay)))
            WakeLoop(); // the loop may be waiting for a later time
    }

    /// <summary>Called (once per wait) to wake the blocked loop from any thread; the engine pushes an SDL event.</summary>
    internal Action? Wake
    {
        set => _wake = value;
    }

    // ── The loop (main thread) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A frame begins: takes the requests it answers.</summary>
    internal void BeginFrame()
    {
        Interlocked.Exchange(ref _requested, 0);
        var now = _now();
        var at = Volatile.Read(ref _nextAt);
        if (at <= now)
            Interlocked.CompareExchange(ref _nextAt, Never, at); // a newer, earlier request stays
    }

    /// <summary>
    /// Whether the next iteration is a frame. When it is not, the loop must call <see cref="BeginWait"/>, check again,
    /// then wait for <paramref name="timeoutTicks"/> (−1: no deadline).
    /// </summary>
    internal bool IsDue(out long timeoutTicks)
    {
        timeoutTicks = -1;
        if (!_onDemand || Volatile.Read(ref _requested) != 0)
            return true;
        var now = _now();
        if (now < Volatile.Read(ref _continuousUntil))
            return true;
        var at = Volatile.Read(ref _nextAt);
        if (at <= now)
            return true;
        if (at != Never)
            timeoutTicks = at - now;
        return false;
    }

    /// <summary>The loop is about to wait: from now on a request wakes it. Call <see cref="IsDue"/> again after this.</summary>
    internal void BeginWait() => Interlocked.Exchange(ref _awake, 0); // a full fence: requests made before it are seen

    /// <summary>The wait ended.</summary>
    internal void EndWait() => Volatile.Write(ref _awake, 1);

    /// <summary>
    /// The tree's delta after a wait: the measured one minus the time spent waiting with no deadline (idle is a pause);
    /// time waited toward a scheduled frame counts, as a long frame does.
    /// </summary>
    internal static double DeltaAfterWait(double measuredSeconds, double discardedSeconds) =>
        Math.Max(0.0, measuredSeconds - discardedSeconds);

    private bool RequestAt(long at)
    {
        var seen = Volatile.Read(ref _nextAt);
        while (at < seen)
        {
            var previous = Interlocked.CompareExchange(ref _nextAt, at, seen);
            if (previous == seen)
                return true;
            seen = previous;
        }

        return false;
    }

    private void WakeLoop()
    {
        if (Interlocked.Exchange(ref _awake, 1) == 0)
            _wake?.Invoke();
    }

    private static long ToTicks(TimeSpan span) =>
        span <= TimeSpan.Zero ? 0 : (long)Math.Min(span.TotalSeconds * Stopwatch.Frequency, long.MaxValue / 4.0);
}
