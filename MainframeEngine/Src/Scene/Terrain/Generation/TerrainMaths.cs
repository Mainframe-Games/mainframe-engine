using System.Runtime.CompilerServices;

namespace MainframeEngine;

/// <summary>
/// The maths of terrain generation. The same recipe has to give the same bytes on every machine, so everything here, and everything that decides a height, uses only what
/// IEEE 754 defines to the last bit: + − × ÷, square roots, <see cref="MathF.Floor"/> and integers. No <see cref="MathF.Sin"/>, <see cref="MathF.Pow"/> or
/// <see cref="MathF.Exp"/>, whose results differ between C libraries, and no <see cref="MathF.FusedMultiplyAdd"/>.
/// </summary>
internal static class TerrainMaths
{
    /// <summary>A sine of <paramref name="turns"/> whole turns, within 0.0011 of the true one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SinTurns(float turns)
    {
        turns -= MathF.Floor(turns + 0.5f);
        var parabola = turns * (8f - 16f * MathF.Abs(turns));
        return parabola * (0.775f + 0.225f * MathF.Abs(parabola));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float CosTurns(float turns) => SinTurns(turns + 0.25f);

    /// <summary>Height over distance of a slope in degrees.</summary>
    public static float Tangent(float degrees)
    {
        var turns = Math.Clamp(degrees, 0f, 89f) / 360f;
        return SinTurns(turns) / CosTurns(turns);
    }

    /// <summary>0 at or below <paramref name="from"/>, 1 at or above <paramref name="to"/>, smooth between them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Smooth(float from, float to, float value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>A well mixed number for a cell of a grid.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Hash(int x, int z, uint seed)
    {
        var h = seed ^ unchecked((uint)x * 0x9E3779B1u) ^ unchecked((uint)z * 0x85EBCA77u);
        h = unchecked((h ^ (h >> 15)) * 0x2C1B3C6Du);
        h = unchecked((h ^ (h >> 12)) * 0x297A2D39u);
        return h ^ (h >> 15);
    }

    /// <summary>Two numbers from 0 up to 1 out of a hash.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (float X, float Z) Pair(uint hash) => ((hash & 0xFFFF) * (1f / 65536f), (hash >> 16) * (1f / 65536f));

    /// <summary>Gradient noise with one cell a unit, from about −1 to 1, and how steep it is along both axes.</summary>
    public static float Noise(float x, float z, uint seed, out float slopeX, out float slopeZ)
    {
        var (fx, fz) = (MathF.Floor(x), MathF.Floor(z));
        var (ix, iz) = ((int)fx, (int)fz);
        var (u, v) = (x - fx, z - fz);
        var (g00x, g00z) = Direction(Hash(ix, iz, seed));
        var (g10x, g10z) = Direction(Hash(ix + 1, iz, seed));
        var (g01x, g01z) = Direction(Hash(ix, iz + 1, seed));
        var (g11x, g11z) = Direction(Hash(ix + 1, iz + 1, seed));
        var n00 = g00x * u + g00z * v;
        var n10 = g10x * (u - 1f) + g10z * v;
        var n01 = g01x * u + g01z * (v - 1f);
        var n11 = g11x * (u - 1f) + g11z * (v - 1f);
        var (su, sv) = (u * u * u * (u * (u * 6f - 15f) + 10f), v * v * v * (v * (v * 6f - 15f) + 10f));
        var (du, dv) = (30f * u * u * (u * (u - 2f) + 1f), 30f * v * v * (v * (v - 2f) + 1f));
        var (a, b) = (Lerp(n00, n10, su), Lerp(n01, n11, su));
        const float scale = 1.5f; // the largest value of unit gradients is about 0.7
        slopeX = scale * (Lerp(Lerp(g00x, g10x, su), Lerp(g01x, g11x, su), sv) + du * Lerp(n10 - n00, n11 - n01, sv));
        slopeZ = scale * (Lerp(Lerp(g00z, g10z, su), Lerp(g01z, g11z, su), sv) + dv * (b - a));
        return scale * Lerp(a, b, sv);
    }

    /// <summary><see cref="Noise(float, float, uint, out float, out float)"/> without its slope.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Noise(float x, float z, uint seed) => Noise(x, z, seed, out _, out _);

    private static (float X, float Z) Direction(uint hash)
    {
        var (x, z) = Pair(hash);
        (x, z) = (x * 2f - 1f, z * 2f - 1f);
        var square = x * x + z * z;
        if (square < 1e-6f)
            return (1f, 0f);
        var scale = 1f / MathF.Sqrt(square);
        return (x * scale, z * scale);
    }
}
