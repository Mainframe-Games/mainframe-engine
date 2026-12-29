namespace MainframeEngine.Ecs;

/// <summary>
/// Counts down in an entity. <see cref="Countdowns"/> moves it on, and
/// <see cref="TimedOut"/> is there for one tick when it ends. See docs/engine/ecs.md#countdowns. <c>default</c> stands still.
/// </summary>
/// <param name="waitTime">Seconds from the start to the timeout.</param>
/// <param name="oneShot">Stops after the first timeout instead of starting again.</param>
[Component]
public struct Countdown(double waitTime, bool oneShot = false)
{
    /// <summary>
    /// Less than this is no time left: 90 steps of 1/60 s add up to a hair less than 1.5 s, and it ends in the 90th all the same.
    /// </summary>
    internal const double Rounding = 1e-9;

    private double _timeLeft = waitTime;

    /// <summary>Seconds from the start to the timeout.</summary>
    public double WaitTime = waitTime;

    /// <summary>Stops after the first timeout instead of starting again.</summary>
    public bool OneShot = oneShot;

    /// <summary>Holds it without stopping it.</summary>
    public bool Paused;

    /// <summary>It is counting, or paused.</summary>
    public bool Running { readonly get; private set; } = true;

    /// <summary>It timed out in its last step. True until the next step, so a system that runs once for each step sees every timeout once.</summary>
    public bool TimedOut { readonly get; private set; }

    /// <summary>Seconds left; 0 when it is stopped.</summary>
    public readonly double TimeLeft => Running ? Math.Max(double.IsNaN(_timeLeft) ? WaitTime : _timeLeft, 0) : 0;

    /// <summary>A second long, and counting from the <see cref="WaitTime"/> that it is given afterwards (a scene file does that).</summary>
    public Countdown()
        : this(1f) => _timeLeft = double.NaN;

    /// <summary>Starts, or starts again, from <see cref="WaitTime"/>.</summary>
    public void Start()
    {
        _timeLeft = WaitTime;
        Running = true;
    }

    /// <summary>Stops it; no timeout comes.</summary>
    public void Stop() => Running = false;

    /// <summary>
    /// Moves it on by <paramref name="delta"/> seconds. At most one timeout comes of a step, and the time past it counts towards the next one.
    /// </summary>
    /// <param name="delta">Seconds.</param>
    /// <returns><see cref="TimedOut"/>.</returns>
    public bool Advance(double delta)
    {
        TimedOut = false;
        if (Paused || !Running)
            return false;
        if (double.IsNaN(_timeLeft)) // its first step
            _timeLeft = WaitTime;
        _timeLeft -= delta;
        if (_timeLeft >= Rounding)
            return false;
        if (OneShot)
            Running = false;
        else
            _timeLeft += WaitTime;
        return TimedOut = true;
    }
}

/// <summary>
/// The system that moves every <see cref="Countdown"/> on in <see cref="Schedule.Update"/>. Add it with <c>Countdowns.AddSystems(tree.Schedules)</c>.
/// A game that counts on the fixed tick calls <see cref="Countdown.Advance"/> from a system of its own instead, on a component of its own that holds the countdown.
/// </summary>
public static partial class Countdowns
{
    [System(Schedule.Update)]
    private static void Count(ref Countdown countdown, Res<ScheduleTime> time) => countdown.Advance(time.Value.Delta);
}
