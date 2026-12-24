namespace MainframeEngine;

/// <summary>
/// The game's random numbers, seeded once per run so a run can be repeated: <c>--seed &lt;n&gt;</c> on
/// <see cref="GameHost"/> (or the seed of the <c>.mfinput</c> file being replayed) gives the same sequence every time;
/// without one the seed comes from the clock and is logged. Use it instead of <see cref="Random.Shared"/> or
/// <c>new Random()</c> in gameplay code (analyzer MF2001). Draw on the main thread: draws from several threads are safe but arrive in a
/// different order each run.
/// </summary>
public static class GameRandom
{
    private static readonly Lock s_gate = new();
    private static Random s_random = new(0);
    private static long s_draws;

    /// <summary>The seed of the current sequence. Setting it restarts the sequence.</summary>
    public static int Seed
    {
        get;
        set
        {
            lock (s_gate)
            {
                field = value;
                s_draws = 0;
                s_random = new Random(value); // a seeded Random keeps its algorithm across .NET versions
            }
        }
    }

    /// <summary>Where the sequence is: the seed and how many numbers were drawn since it was set.</summary>
    internal static (int Seed, long Draws) Position
    {
        get
        {
            lock (s_gate)
                return (Seed, s_draws);
        }
    }

    static GameRandom() => Seed = Environment.TickCount;

    /// <summary>A non-negative integer.</summary>
    public static int Next()
    {
        lock (s_gate)
        {
            s_draws++;
            return s_random.Next();
        }
    }

    /// <summary>An integer in [0, <paramref name="maxExclusive"/>).</summary>
    public static int Next(int maxExclusive)
    {
        lock (s_gate)
        {
            s_draws++;
            return s_random.Next(maxExclusive);
        }
    }

    /// <summary>An integer in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>).</summary>
    public static int Next(int minInclusive, int maxExclusive)
    {
        lock (s_gate)
        {
            s_draws++;
            return s_random.Next(minInclusive, maxExclusive);
        }
    }

    /// <summary>A float in [0, 1).</summary>
    public static float NextSingle()
    {
        lock (s_gate)
        {
            s_draws++;
            return s_random.NextSingle();
        }
    }

    /// <summary>A double in [0, 1).</summary>
    public static double NextDouble()
    {
        lock (s_gate)
        {
            s_draws++;
            return s_random.NextDouble();
        }
    }

    /// <summary>A float in [<paramref name="min"/>, <paramref name="max"/>).</summary>
    public static float Range(float min, float max)
    {
        lock (s_gate)
        {
            s_draws++;
            return min + (max - min) * s_random.NextSingle();
        }
    }
}
