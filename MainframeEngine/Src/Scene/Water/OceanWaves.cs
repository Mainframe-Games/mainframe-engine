using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The CPU replica of <see cref="WaterMaterial3D"/>'s open-ocean waves (<c>include/ocean_waves.slang</c>, ADR 0298):
/// 12 Gerstner waves following the wind, unfiltered, for <see cref="Ecs.Ocean"/>'s water queries. The tables and the
/// rounding are the shader's (<c>OceanWavesTests</c> parses the shader); the clock is <see cref="SceneTree.ShaderTime"/>.
/// </summary>
/// <remarks>
/// Wave i has wavelength λᵢ = <see cref="WaterMaterial3D.WaveLength"/> × 0.72ⁱ, a direction turned from the wind's by
/// <see cref="WaterMaterial3D.WaveSpread"/> / 2 × <see cref="Direction"/>[i], deep-water speed ω = √(g k) rounded to whole
/// turns per <see cref="SceneTree.ShaderTimePeriod"/> (seamless at the clock's wrap), amplitude ∝ λᵢ scaled so 4 × the
/// height's standard deviation is the significant height, and Finch's steepness Qᵢ = choppiness / (12 kᵢaᵢ). A value
/// type: building one and sampling it allocate nothing.
/// </remarks>
public readonly struct OceanWaves
{
    /// <summary>Waves in the sum.</summary>
    public const int Count = 12;

    /// <summary>1 / (4 √(Σ ratioᵢ² / 2)): aᵢ = Hs × this × ratioᵢ.</summary>
    public const float AmplitudeScale = 0.24541f;

    // Arrays, not spans of constants: without optimization every read of such a span makes a new array.
    private static readonly float[] s_lengthRatio = [1f, 0.72f, 0.5184f, 0.373248f, 0.26873856f, 0.19349176f, 0.13931407f, 0.10030613f, 0.07222041f, 0.0519987f, 0.03743906f, 0.02695612f];
    private static readonly float[] s_direction = [0f, -0.62f, 0.55f, -0.21f, 0.83f, -0.94f, 0.33f, -0.47f, 0.71f, -0.08f, 0.96f, -0.77f];
    private static readonly float[] s_phase = [0f, 2.41f, 4.87f, 1.13f, 3.62f, 5.71f, 0.58f, 2.96f, 4.25f, 1.79f, 5.18f, 3.3f];

    /// <summary>Gravity in the dispersion relation, m/s².</summary>
    public const float Gravity = 9.81f;

    /// <summary>λᵢ / λ₀ (0.72ⁱ).</summary>
    public static ReadOnlySpan<float> LengthRatio => s_lengthRatio;

    /// <summary>Each wave's turn from the wind, in −1..1 of half the spread.</summary>
    public static ReadOnlySpan<float> Direction => s_direction;

    /// <summary>Each wave's phase, radians.</summary>
    public static ReadOnlySpan<float> Phase => s_phase;

    private readonly float _height;
    private readonly float _length;
    private readonly float _choppiness;
    private readonly float _halfSpread;
    private readonly float _windAngle;
    private readonly float _macroVariation;

    /// <param name="height">Significant height after the wind (m).</param>
    /// <param name="length">The longest wave (m).</param>
    /// <param name="choppiness">0..1.</param>
    /// <param name="spreadDegrees">Spread of directions around the wind.</param>
    /// <param name="windDirection">The direction the wind blows towards (its XZ part is used; calm or vertical: +X).</param>
    /// <param name="macroVariation">± fraction of height varied over 1.9 km (<see cref="WaterMaterial3D.MacroVariation"/>).</param>
    public OceanWaves(float height, float length, float choppiness, float spreadDegrees, Vector3 windDirection, float macroVariation = 0f)
    {
        _height = MathF.Max(height, 0f);
        _length = MathF.Max(length, 0.01f);
        _choppiness = Math.Clamp(choppiness, 0f, 1f);
        _halfSpread = 0.5f * Math.Clamp(spreadDegrees, 0f, 360f) * (MathF.PI / 180f);
        var w = new Vector2(windDirection.X, windDirection.Z);
        var l = w.Length();
        w = l > 1e-4f ? w / l : Vector2.UnitX;
        _windAngle = MathF.Atan2(w.Y, w.X);
        _macroVariation = Math.Clamp(macroVariation, 0f, 1f);
    }

    /// <summary>
    /// The waves <paramref name="material"/> draws under <paramref name="environment"/>'s wind (none: calm, towards +X):
    /// the height × the wind response, as the shader does.
    /// </summary>
    public static OceanWaves Under(WaterMaterial3D material, SceneEnvironment? environment)
    {
        ArgumentNullException.ThrowIfNull(material);
        var strength = environment?.WindStrength ?? 0f;
        var direction = environment?.WindDirection ?? Vector3.UnitX;
        var response = Math.Clamp(material.WindResponse, 0f, 1f);
        var height = material.WaveHeight * (1f + (strength - 1f) * response);
        return new OceanWaves(height, material.WaveLength, material.WaveChoppiness, material.WaveSpread, direction, material.MacroVariation);
    }

    /// <summary>True when the sum has any height.</summary>
    public bool IsCalm => !(_height > 0f);

    /// <summary>
    /// The significant height at a rest position (the macro variation applied), as <c>oceanHeight</c> computes it.
    /// </summary>
    public float SignificantHeightAt(Vector2 xz)
    {
        var h = _height;
        if (_macroVariation > 0f)
            h *= 1f + _macroVariation * (WaterNoise(xz * (1f / 1900f) + new Vector2(17.3f, 5.9f)) * 2f - 1f);
        return MathF.Max(h, 0f);
    }

    /// <summary>Wave <paramref name="i"/>'s direction of travel (world XZ, unit).</summary>
    public Vector2 WaveDirection(int i)
    {
        var angle = _windAngle + _halfSpread * Direction[i];
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }

    /// <summary>Whole turns per <see cref="SceneTree.ShaderTimePeriod"/> of a wave with wavenumber <paramref name="k"/>.</summary>
    public static float Turns(float k) =>
        MathF.Max(MathF.Round(MathF.Sqrt(Gravity * k) * (float)(SceneTree.ShaderTimePeriod / (2.0 * Math.PI)), MidpointRounding.AwayFromZero), 1f);

    /// <summary>
    /// A period in seconds rounded so a whole number of periods fits <see cref="SceneTree.ShaderTimePeriod"/> (0 or less:
    /// 0, which the shader reads as the longest wave's period).
    /// </summary>
    public static float ClockPeriodDivisor(float seconds)
    {
        if (!(seconds > 0f))
            return 0f;
        var count = Math.Max(1.0, Math.Round(SceneTree.ShaderTimePeriod / seconds));
        return (float)(SceneTree.ShaderTimePeriod / count);
    }

    /// <summary>The displacement (m) of the surface point at rest position <paramref name="x0"/> at shader clock <paramref name="time"/>.</summary>
    public Vector3 Displacement(Vector2 x0, double time)
    {
        var h = SignificantHeightAt(x0);
        if (!(h > 0f))
            return Vector3.Zero;
        var s = 2f * MathF.PI * AmplitudeScale * h / _length;
        var q = _choppiness / (12f * MathF.Max(s, 0.01f));
        var cycle = time / SceneTree.ShaderTimePeriod;
        var offset = Vector3.Zero;
        for (var i = 0; i < Count; i++)
        {
            var lambda = _length * LengthRatio[i];
            var k = 2f * MathF.PI / lambda;
            var d = WaveDirection(i);
            var turns = Turns(k) * cycle;
            var theta = k * Vector2.Dot(d, x0) - 2.0 * Math.PI * (turns - Math.Floor(turns)) + Phase[i];
            var (sn, cs) = Math.SinCos(theta);
            var a = s / k;
            offset += new Vector3(q * a * d.X * (float)cs, a * (float)sn, q * a * d.Y * (float)cs);
        }

        return offset;
    }

    /// <summary>The waves at a time as <c>seaWave</c> of include/mainframe/sea_waves.slang takes them, without the pull of the crests: wave vector (XY), amplitude (Z), phase (W).</summary>
    /// <param name="to"><see cref="Count"/> of them.</param>
    /// <param name="middle">What the places are measured from, world XZ.</param>
    /// <param name="across">The axis they are measured along; the second one is at a right angle to it.</param>
    /// <param name="time">The shader clock.</param>
    internal void CopyTo(Span<Vector4> to, Vector2 middle, Vector2 across, double time)
    {
        var steepness = 2f * MathF.PI * AmplitudeScale * SignificantHeightAt(middle) / _length;
        var cycle = time / SceneTree.ShaderTimePeriod;
        for (var i = 0; i < Count; i++)
        {
            var k = 2f * MathF.PI / (_length * LengthRatio[i]);
            var d = WaveDirection(i);
            var phase = (double)k * Vector2.Dot(d, middle) - 2.0 * Math.PI * (Turns(k) * cycle % 1.0) + Phase[i];
            to[i] = new Vector4(k * Vector2.Dot(d, across), k * Vector2.Dot(d, new Vector2(-across.Y, across.X)), steepness / k, (float)Math.IEEERemainder(phase, Math.Tau));
        }
    }

    /// <summary>
    /// The surface height (m, relative to sea level) above the world XZ <paramref name="xz"/>: the rest position whose
    /// displaced point lies over it, found by eight fixed-point steps x₀ ← p − D_xz(x₀) (each shrinks the error by at most
    /// the choppiness), then its vertical displacement.
    /// </summary>
    public float HeightAt(Vector2 xz, double time)
    {
        if (IsCalm)
            return 0f;
        var x0 = xz;
        for (var step = 0; step < 8; step++)
        {
            var d = Displacement(x0, time);
            x0 = xz - new Vector2(d.X, d.Z);
        }

        return Displacement(x0, time).Y;
    }

    // include/ocean_waves.slang's waterHash / waterNoise, in the same float arithmetic.
    internal static float WaterHash(Vector2 p)
    {
        var p3 = Frac(new Vector3(p.X, p.Y, p.X) * 0.1031f);
        p3 += new Vector3(Vector3.Dot(p3, new Vector3(p3.Y, p3.Z, p3.X) + new Vector3(33.33f)));
        return Frac((p3.X + p3.Y) * p3.Z);
    }

    internal static float WaterNoise(Vector2 p)
    {
        var i = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
        var f = p - i;
        f = f * f * (new Vector2(3f) - 2f * f);
        var a = WaterHash(i);
        var b = WaterHash(i + new Vector2(1f, 0f));
        var c = WaterHash(i + new Vector2(0f, 1f));
        var d = WaterHash(i + new Vector2(1f, 1f));
        var ab = a + (b - a) * f.X;
        var cd = c + (d - c) * f.X;
        return ab + (cd - ab) * f.Y;
    }

    private static float Frac(float x) => x - MathF.Floor(x);

    private static Vector3 Frac(Vector3 v) => new(Frac(v.X), Frac(v.Y), Frac(v.Z));
}
