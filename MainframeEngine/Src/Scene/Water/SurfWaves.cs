using System.Numerics;
using System.Runtime.CompilerServices;

namespace MainframeEngine;

/// <summary>
/// The waves of the open sea, a sum of <see cref="Count"/> sines that run towards the beach. The patch is steered to them at its edge
/// (<c>seaWaves</c> in include/mainframe/shallow_water.slang).
/// </summary>
internal static class SurfWaves
{
    public const int Count = 4;

    // Metres between crests, share of the height, angle to the shore's normal and phase in radians. The lengths have no common
    // multiple, so that waves come in sets.
    private static readonly (float Length, float Share, float Angle, float Phase)[] s_waves =
    [
        (31f, 0.42f, 0.05f, 0f),
        (24.5f, 0.3f, -0.12f, 1.9f),
        (17f, 0.18f, 0.16f, 4.1f),
        (12.3f, 0.1f, -0.2f, 2.7f),
    ];

    /// <summary>Wave vector (XY), amplitude in metres (Z) and phase (W) of each wave after <paramref name="seconds"/>.</summary>
    /// <param name="height">Metres above the still sea when all crests meet.</param>
    /// <param name="depth">Metres of water at the edge.</param>
    /// <param name="seconds">The time.</param>
    public static Waves At(float height, float depth, double seconds)
    {
        var waves = new Waves();
        for (var i = 0; i < Count; i++)
        {
            var (length, share, angle, phase) = s_waves[i];
            var number = MathF.Tau / length;
            var turns = Math.Sqrt(9.81 * number * Math.Tanh(number * depth));
            // The phase is taken round here, in double, so that it is as exact after an hour as at the start.
            var turned = (float)Math.IEEERemainder(phase - turns * seconds, Math.Tau);
            waves[i] = new Vector4(number * MathF.Cos(angle), number * MathF.Sin(angle), height * share, turned);
        }

        return waves;
    }

    [InlineArray(Count)]
    public struct Waves
    {
        private Vector4 _first;
    }
}
