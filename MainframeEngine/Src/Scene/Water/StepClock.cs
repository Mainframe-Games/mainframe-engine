namespace MainframeEngine;

/// <summary>
/// Turns frames of any length into steps of a fixed one. A frame takes at most <paramref name="most"/> of them; what is owed
/// beyond that is let go, so after a long frame the water runs slow for a moment instead of falling further behind.
/// </summary>
internal struct StepClock(double step, int most)
{
    // Of a step: a frame that is exactly some steps long must not come out one short by rounding.
    private const double Tolerance = 1e-3;

    private double _owed;

    /// <summary>The steps to take in a frame of <paramref name="delta"/> seconds.</summary>
    public int Take(double delta)
    {
        _owed += delta / step;
        var due = (int)Math.Floor(_owed + Tolerance);
        if (due > most)
        {
            _owed = 0;
            return most;
        }

        _owed -= due;
        return due;
    }
}
