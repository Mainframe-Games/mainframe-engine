using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The path a <see cref="DayNightCycle"/>'s sun takes over one day (#261, ADR 0300): what a relightable probe bake
/// precomputes the sun's visibility along. <see cref="Keys"/> key hours spread evenly between sunrise and sunset; the
/// visibility at any hour is the linear blend of the two keys around it, and 0 while the sun is down.
/// </summary>
public readonly record struct ProbeSunPath(float Latitude, int DayOfYear, float NorthDegrees)
{
    /// <summary>Key hours along the path.</summary>
    public const int Keys = 16;

    /// <summary>The path of <paramref name="cycle"/>'s sun (its latitude, day of the year and north).</summary>
    public static ProbeSunPath Of(DayNightCycle cycle) => new(cycle.Latitude, cycle.DayOfYear, cycle.NorthDegrees);

    /// <summary>
    /// Sunrise and sunset in hours (the sun's elevation crosses 0°), found to a minute. Polar day: 0 and 24; polar night:
    /// both 12.
    /// </summary>
    public (float Rise, float Set) Daylight()
    {
        if (SunDirection(12f).Y <= 0f)
            return (12f, 12f);
        if (SunDirection(0f).Y > 0f)
            return (0f, 24f);
        return (Crossing(this, 0f, 12f), Crossing(this, 12f, 24f));

        // The elevation changes sign once between a and b (noon is up, midnight down): bisect.
        static float Crossing(ProbeSunPath path, float a, float b)
        {
            var upAtA = path.SunDirection(a).Y > 0f;
            for (var i = 0; i < 24; i++)
            {
                var m = 0.5f * (a + b);
                if (path.SunDirection(m).Y > 0f == upAtA)
                    a = m;
                else
                    b = m;
            }

            return 0.5f * (a + b);
        }
    }

    /// <summary>The hour of key <paramref name="key"/> (0 … <see cref="Keys"/> − 1).</summary>
    public float KeyHour(int key)
    {
        var (rise, set) = Daylight();
        return rise + (set - rise) * key / (Keys - 1);
    }

    /// <summary>The unit direction towards the sun at <paramref name="hours"/>.</summary>
    public Vector3 SunDirection(float hours) => SolarPosition.SunDirection(hours, Latitude, DayOfYear, NorthDegrees);

    /// <summary>
    /// Where <paramref name="hours"/> falls between the keys: the key below (<paramref name="key"/>, the next is
    /// <paramref name="key"/> + 1) and the blend <paramref name="fraction"/>. False while the sun is down.
    /// </summary>
    public static bool Locate(float hours, float rise, float set, out int key, out float fraction)
    {
        key = 0;
        fraction = 0f;
        if (!(set > rise) || hours < rise || hours > set)
            return false;
        var position = (hours - rise) / (set - rise) * (Keys - 1);
        key = Math.Clamp((int)position, 0, Keys - 2);
        fraction = Math.Clamp(position - key, 0f, 1f);
        return true;
    }
}

/// <summary>
/// What a relightable probe bake keeps to relight later (#261, ADR 0300; memory only, hung off
/// <see cref="LightProbeData.Relight"/>): per valid probe, <see cref="ProbeBakeSettings.RelightRays"/> rays (the directions
/// come back from the seed, the probe and the ray index exactly as the bake made them, so they are not stored), the hits
/// as 8 packed bytes each, the sun's 4-bit visibility at each hit at the <see cref="ProbeSunPath.Keys"/> keys (8 bytes),
/// which neighbours the bake's fix-up averaged for each invalid probe, and the bake's raw (unblurred) coefficients of its
/// last pass, where a relight starts.
/// </summary>
internal sealed class ProbeRelightData
{
    /// <summary>The <c>pass</c> argument of the recorded rays' rotation (past any bounce pass).</summary>
    public const int RecordPass = 1000;

    public required ProbeGrid Grid { get; init; }
    public required float[] Ground { get; init; }
    public required Vector3[] Positions { get; init; }
    public required bool[] Valid { get; init; }

    /// <summary>Per invalid probe, the neighbours the bake's fix-up averaged: bits −x, +x, −y, +y, −z, +z (0 for a valid probe).</summary>
    public required byte[] Neighbours { get; init; }

    /// <summary>The bake's coefficients after its last pass's fix-up, before the blur (<see cref="LightProbeData.CoefficientsPerProbe"/> per probe).</summary>
    public required float[] Raw { get; init; }

    /// <summary>Per probe, which of its rays hit something.</summary>
    public required ulong[] HitMask { get; init; }

    /// <summary>Per probe, the index of its first hit in <see cref="Hits"/> (one more entry at the end: the hit count).</summary>
    public required int[] HitStart { get; init; }

    /// <summary>The packed hits (<see cref="PackHit"/>).</summary>
    public required ulong[] Hits { get; init; }

    /// <summary>Per hit, the sun's visibility at each key, 4 bits each (key 0 lowest).</summary>
    public required ulong[] SunKeys { get; init; }

    public required int Seed { get; init; }
    public required int Rays { get; init; }
    public required ProbeSunPath Path { get; init; }

    /// <summary>Sunrise and sunset of <see cref="Path"/>.</summary>
    public required float Rise { get; init; }

    public required float Set { get; init; }

    /// <summary>Bounce passes of the bake (sweeps a relight runs after a sun step before it goes idle).</summary>
    public required int Bounces { get; init; }

    public required bool Blur { get; init; }

    /// <summary>Probes in the grid.</summary>
    public int ProbeCount => Valid.Length;

    /// <summary>CPU bytes held (the hit table, the masks and the raw coefficients).</summary>
    public long Bytes => Hits.Length * 16L + HitMask.Length * 8L + HitStart.Length * 4L + Neighbours.Length + Valid.Length +
                         Raw.Length * 4L + Positions.Length * 12L + Ground.Length * 4L;

    // ── Packing ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly float[] SrgbTable = BuildSrgbTable();

    private static float[] BuildSrgbTable()
    {
        var table = new float[256];
        for (var i = 0; i < 256; i++)
            table[i] = ColorSpace.SrgbToLinear(i / 255f);
        return table;
    }

    /// <summary>
    /// Packs a hit: distance (half), normal (octahedral, 8 + 8 bits), albedo (sRGB 8-bit RGB), and a kind byte (bit 7: a
    /// leaf, whose normal is the ray's reverse; bits 0–3: its transmission × 15).
    /// </summary>
    public static ulong PackHit(float t, Vector3 normal, Vector3 albedo, bool leaf, float transmission)
    {
        var half = BitConverter.HalfToUInt16Bits((Half)t);
        var oct = leaf ? 0u : EncodeOctahedral(normal);
        var srgb = ColorSpace.LinearToSrgb(Vector3.Clamp(albedo, Vector3.Zero, Vector3.One));
        var r = (ulong)MathF.Round(srgb.X * 255f);
        var g = (ulong)MathF.Round(srgb.Y * 255f);
        var b = (ulong)MathF.Round(srgb.Z * 255f);
        var kind = leaf ? 0x80u | (uint)Math.Clamp(MathF.Round(transmission * 15f), 0f, 15f) : 0u;
        return half | ((ulong)oct << 16) | (r << 32) | (g << 40) | (b << 48) | ((ulong)kind << 56);
    }

    /// <summary>The hit's distance.</summary>
    public static float HitDistance(ulong hit) => (float)BitConverter.UInt16BitsToHalf((ushort)hit);

    /// <summary>The hit's surface normal (a leaf's is the ray's reverse: not stored).</summary>
    public static Vector3 HitNormal(ulong hit) => DecodeOctahedral((uint)(hit >> 16) & 0xFFFF);

    /// <summary>The hit's linear albedo.</summary>
    public static Vector3 HitAlbedo(ulong hit) =>
        new(SrgbTable[(int)(hit >> 32) & 0xFF], SrgbTable[(int)(hit >> 40) & 0xFF], SrgbTable[(int)(hit >> 48) & 0xFF]);

    /// <summary>True for a leaf (a scattering event in the canopy).</summary>
    public static bool HitIsLeaf(ulong hit) => (hit >> 63) != 0;

    /// <summary>A leaf hit's transmission.</summary>
    public static float HitTransmission(ulong hit) => ((uint)(hit >> 56) & 0xF) * (1f / 15f);

    /// <summary>Packs the sun's visibility (0 … 1) at the keys, 4 bits each.</summary>
    public static ulong PackKeys(ReadOnlySpan<float> visibility)
    {
        ulong keys = 0;
        for (var k = 0; k < visibility.Length && k < ProbeSunPath.Keys; k++)
            keys |= (ulong)Math.Clamp(MathF.Round(visibility[k] * 15f), 0f, 15f) << (4 * k);
        return keys;
    }

    /// <summary>Key <paramref name="key"/>'s visibility.</summary>
    public static float KeyVisibility(ulong keys, int key) => ((uint)(keys >> (4 * key)) & 0xF) * (1f / 15f);

    // Octahedral normal encoding (Cigolle et al. 2014), 8 bits per axis.
    private static uint EncodeOctahedral(Vector3 n)
    {
        n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
        var u = n.X;
        var v = n.Z;
        if (n.Y < 0f)
        {
            (u, v) = ((1f - MathF.Abs(v)) * (u >= 0f ? 1f : -1f), (1f - MathF.Abs(u)) * (v >= 0f ? 1f : -1f));
        }

        var qu = (uint)Math.Clamp(MathF.Round((u * 0.5f + 0.5f) * 255f), 0f, 255f);
        var qv = (uint)Math.Clamp(MathF.Round((v * 0.5f + 0.5f) * 255f), 0f, 255f);
        return qu | (qv << 8);
    }

    private static Vector3 DecodeOctahedral(uint packed)
    {
        var u = (packed & 0xFF) * (2f / 255f) - 1f;
        var v = ((packed >> 8) & 0xFF) * (2f / 255f) - 1f;
        var y = 1f - MathF.Abs(u) - MathF.Abs(v);
        if (y < 0f)
        {
            (u, v) = ((1f - MathF.Abs(v)) * (u >= 0f ? 1f : -1f), (1f - MathF.Abs(u)) * (v >= 0f ? 1f : -1f));
        }

        return Vector3.Normalize(new Vector3(u, y, v));
    }
}
