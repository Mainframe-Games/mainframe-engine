namespace MainframeEngine;

/// <summary>Takes the stretches of clip time a step goes through.</summary>
internal interface IClipStretches
{
    /// <summary>One stretch without a wrap, in play direction.</summary>
    void Pass(double from, double to, bool includeFrom, bool includeTo);
}

/// <summary>How time goes on in a clip: to its end, around, or back and forth.</summary>
internal static class ClipClock
{
    /// <summary>
    /// Moves <paramref name="position"/> on by <paramref name="step"/>, which <paramref name="speed"/> is in already: a clip that goes back and forth
    /// turns its sign at the ends.
    /// </summary>
    /// <returns>True when a clip that does not loop reached its end.</returns>
    public static bool Advance<T>(ref double position, ref float speed, double step, double length, AnimationLoopMode mode, bool inclusive, ref T stretches)
        where T : struct, IClipStretches, allows ref struct
    {
        var previous = position;
        var next = previous + step;
        var finished = false;
        switch (mode)
        {
            case AnimationLoopMode.None:
                if (step > 0 && next >= length)
                {
                    next = length;
                    finished = true;
                }
                else if (step < 0 && next <= 0)
                {
                    next = 0;
                    finished = true;
                }

                stretches.Pass(previous, next, inclusive, true);
                break;
            case AnimationLoopMode.Linear when length > 0:
                if (step >= 0)
                {
                    while (step > 0 && next >= length) // one that starts at its end, to play backwards, stays there
                    {
                        stretches.Pass(previous, length, inclusive, false);
                        previous = 0;
                        inclusive = true;
                        next -= length;
                    }
                }
                else
                {
                    while (next < 0)
                    {
                        stretches.Pass(previous, 0, inclusive, true);
                        previous = length;
                        inclusive = false;
                        next += length;
                    }
                }

                stretches.Pass(previous, next, inclusive, true);
                break;
            case AnimationLoopMode.PingPong when length > 0:
                for (var bounces = 0; (next > length || next < 0) && bounces < 64; bounces++)
                {
                    var edge = next > length ? length : 0;
                    stretches.Pass(previous, edge, inclusive, true);
                    next = 2 * edge - next;
                    previous = edge;
                    inclusive = false;
                    speed = -speed;
                }

                stretches.Pass(previous, next, inclusive, true);
                break;
            default:
                next = 0;
                break;
        }

        position = next;
        return finished;
    }

    /// <summary>Whether a stretch goes over a key at <paramref name="t"/>.</summary>
    public static bool Crosses(double t, double from, double to, bool forward, bool includeFrom, bool includeTo) => forward
        ? (includeFrom ? t >= from : t > from) && (includeTo ? t <= to : t < to)
        : (includeFrom ? t <= from : t < from) && (includeTo ? t >= to : t > to);
}
