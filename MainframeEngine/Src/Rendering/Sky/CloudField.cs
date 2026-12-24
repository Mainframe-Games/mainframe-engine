using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// The cloud field shared by every cloud tier (ADR 0297), the C# mirror of <c>include/clouds.slang</c>: the same integer
/// hash and float arithmetic, so the CPU and the shaders agree (tests, the Volumetric tier's baked weather texture).
/// </summary>
/// <remarks>
/// <para><b>Noise.</b> Three octaves of tiling gradient noise in units of <see cref="Sky.CloudScale"/>: base cells 2 units
/// wide, then octaves at about 2 × and 4 × the frequency on lattices rotated 26.6° and 14° and shifted, so the field
/// repeats every 8 × scale and no lattice line or vertex is shared (a value noise on aligned lattices pinned a critical
/// point with straight, axis-aligned contours to every vertex: issue #299's wedges). The sum is stretched by
/// <see cref="Stretch"/> to spread FBM's bunched values over 0..1.</para>
/// <para><b>Coverage.</b> <c>density = saturate((n − (1.1 − 1.2 c)) / 0.25)</c>: 0 draws nothing, about c of the sky is
/// covered, and 1 is a closed overcast (every point at least 0.4).</para>
/// <para><b>Shadow</b> of a directional light at p: follow the light to the layer's middle, take the density there,
/// <c>T = exp(−density · σ · thickness / max(L.y, 0.05))</c>, <c>lerp(1, T, strength)</c>, fading to 1 from the layer's
/// base to its top.</para>
/// </remarks>
public static class CloudField
{
    /// <summary>The base octave's lattice period in cells: the field tiles every this × <see cref="Sky.CloudScale"/>.</summary>
    public const int Period = 8;

    /// <summary>The lowest light elevation (sine) the shadow and the light paths use, so a low sun's path stays finite.</summary>
    public const float MinLightY = 0.05f;

    /// <summary>The density ramp's width in noise units: the soft edge of a cloud.</summary>
    public const float EdgeWidth = 0.25f;

    /// <summary>
    /// The stretch of the FBM sum (about −0.7..0.7, bunched around 0) to 0..1
    /// (<c>smoothstep(StretchLow, StretchHigh, n)</c>), chosen so about the coverage's fraction of the sky is covered.
    /// </summary>
    public const float StretchLow = -0.25f, StretchHigh = 0.25f;

    /// <summary>The PCG hash (<c>pcgHash</c> in the shaders).</summary>
    public static uint Hash(uint v)
    {
        var s = unchecked(v * 747796405u + 2891336453u);
        var w = unchecked(((s >> (int)((s >> 28) + 4u)) ^ s) * 277803737u);
        return (w >> 22) ^ w;
    }

    // One octave: gradient noise on the lattice q = ½ M p + Shift, with M = [[A, B], [−B, A]] a scaled rotation by
    // atan(B / A) (frequency ½ √(A² + B²) cells per scale unit). Integer A and B keep the field tiling every Period: a
    // period moves q by 4 M e, which maps lattice cells to cells.
    private readonly record struct Octave(int A, int B, float ShiftX, float ShiftY, uint Seed, float Weight);

    // Base cells 2 scale units wide (a gradient noise's blobs are half a value noise's), then octaves at about 2 × and
    // 4 × the frequency, each rotated (26.6°, 14°) and shifted, so no two octaves share a lattice line or vertex (issue #299).
    private static readonly Octave[] s_octaves =
    [
        new(1, 0, 0.31f, 0.67f, 0x9e3779b9u, 0.5f),
        new(2, 1, 0.53f, 0.19f, 0x85ebca6bu, 0.25f),
        new(4, 1, 0.77f, 0.41f, 0xc2b2ae35u, 0.125f),
    ];

    // The unit gradient at lattice cell (x, y) of an octave: hashed from the cell's place in one period of the field, so
    // the gradients tile with it. adj(M) (x, y) = det · M⁻¹ (x, y) is the cell in p, × det / 2; a period is 4 det there.
    private static Vector2 Gradient(int x, int y, in Octave o)
    {
        var det = o.A * o.A + o.B * o.B;
        var wrap = 4 * det;
        var i = Wrap(o.A * x - o.B * y, wrap);
        var j = Wrap(o.B * x + o.A * y, wrap);
        var h = Hash(unchecked((uint)i + Hash((uint)j ^ o.Seed)));
        var (sin, cos) = MathF.SinCos((h & 0xffffu) * (MathF.Tau / 65536f));
        return new Vector2(cos, sin);

        static int Wrap(int v, int n) => ((v % n) + n) % n;
    }

    // Gradient noise (Perlin's, quintic fade) of one octave at p (scale units): about −0.7..0.7, 0 at the octave's own
    // vertices but with a random slope there, so the sum has no critical point pinned to a lattice vertex.
    private static float GradientNoise(Vector2 p, in Octave o)
    {
        var q = 0.5f * new Vector2(o.A * p.X + o.B * p.Y, -o.B * p.X + o.A * p.Y) + new Vector2(o.ShiftX, o.ShiftY);
        var fx = MathF.Floor(q.X);
        var fy = MathF.Floor(q.Y);
        int x = (int)fx, y = (int)fy;
        float tx = q.X - fx, ty = q.Y - fy;
        var a = Vector2.Dot(Gradient(x, y, o), new Vector2(tx, ty));
        var b = Vector2.Dot(Gradient(x + 1, y, o), new Vector2(tx - 1f, ty));
        var c = Vector2.Dot(Gradient(x, y + 1, o), new Vector2(tx, ty - 1f));
        var d = Vector2.Dot(Gradient(x + 1, y + 1, o), new Vector2(tx - 1f, ty - 1f));
        var ux = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
        var uy = ty * ty * ty * (ty * (ty * 6f - 15f) + 10f);
        var bottom = a + (b - a) * ux;
        var top = c + (d - c) * ux;
        return bottom + (top - bottom) * uy;
    }

    /// <summary>The stretched FBM (0..1) at <paramref name="p"/>, in units of the cloud scale.</summary>
    public static float Noise(Vector2 p)
    {
        var n = 0f;
        foreach (ref readonly var octave in s_octaves.AsSpan())
            n += octave.Weight * GradientNoise(p, octave);
        return Stretch(n / 0.875f);
    }

    /// <summary>smoothstep(<see cref="StretchLow"/>, <see cref="StretchHigh"/>, n).</summary>
    public static float Stretch(float n)
    {
        var t = Math.Clamp((n - StretchLow) / (StretchHigh - StretchLow), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>The relative density (0..1) of noise value <paramref name="n"/> at <paramref name="coverage"/>.</summary>
    public static float Coverage(float n, float coverage)
    {
        if (coverage <= 0f)
            return 0f;
        return Math.Clamp((n - (1.1f - 1.2f * coverage)) / EdgeWidth, 0f, 1f);
    }

    /// <summary>The baked field's size (texels per side, a power of two): one period of <see cref="Noise"/>.</summary>
    public const int TextureSize = 512;

    private static ushort[]? s_texels;

    /// <summary>
    /// The baked field the shaders read (set 0 binding 12, <see cref="FrameContext.CloudFieldBinding"/>): <see cref="Noise"/>
    /// at each texel's centre over one period (<see cref="Period"/> scale units), 16-bit. Deterministic; computed once per
    /// process.
    /// </summary>
    public static ReadOnlySpan<ushort> Texels()
    {
        if (s_texels is { } cached)
            return cached;
        const int n = TextureSize;
        const float step = (float)Period / n;
        var texels = new ushort[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                texels[y * n + x] = (ushort)Math.Clamp((int)MathF.Round(Noise(new Vector2((x + 0.5f) * step, (y + 0.5f) * step)) * 65535f), 0, 65535);
        return s_texels = texels;
    }

    /// <summary>
    /// The baked field at <paramref name="p"/> (scale units), bilinear between texel centres and wrapping:
    /// <c>cloudFieldAt</c> in <c>clouds.slang</c>.
    /// </summary>
    public static float Sample(Vector2 p)
    {
        var texels = Texels();
        const int n = TextureSize;
        var t = p * (n / (float)Period) - new Vector2(0.5f);
        var fx = MathF.Floor(t.X);
        var fy = MathF.Floor(t.Y);
        int x = (int)fx, y = (int)fy;
        float tx = t.X - fx, ty = t.Y - fy;
        float a = At(texels, x, y), b = At(texels, x + 1, y), c = At(texels, x, y + 1), d = At(texels, x + 1, y + 1);
        var bottom = a + (b - a) * tx;
        var top = c + (d - c) * tx;
        return bottom + (top - bottom) * ty;

        static float At(ReadOnlySpan<ushort> texels, int i, int j) =>
            texels[(j & (TextureSize - 1)) * TextureSize + (i & (TextureSize - 1))] / 65535f;
    }

    /// <summary>The relative density (0..1) of the layer above world <paramref name="xz"/> for packed rows <paramref name="rows"/>.</summary>
    public static float Density(in CloudFrameData rows, Vector2 xz)
    {
        if (!rows.Active)
            return 0f;
        var p = (xz - new Vector2(rows.Field.X, rows.Field.Y)) * rows.Field.Z;
        return Coverage(Sample(p), rows.Layer.Z);
    }

    /// <summary>
    /// The cloud shadow (1 = lit) at world <paramref name="point"/> of a directional light shining from
    /// <paramref name="towardsLight"/> (unit vector towards the light): <c>cloudShadow</c> in <c>clouds.slang</c>.
    /// </summary>
    public static float Shadow(in CloudFrameData rows, Vector3 point, Vector3 towardsLight)
    {
        if (!rows.Active || rows.Field.W <= 0f)
            return 1f;
        var baseY = rows.Layer.X;
        var thickness = MathF.Max(rows.Layer.Y, 1f);
        var top = baseY + thickness;
        if (point.Y >= top)
            return 1f;
        var mid = baseY + 0.5f * thickness;
        var ly = MathF.Max(towardsLight.Y, MinLightY);
        var xz = new Vector2(point.X, point.Z) + new Vector2(towardsLight.X, towardsLight.Z) * ((mid - point.Y) / ly);
        var density = Density(rows, xz);
        var transmittance = MathF.Exp(-density * rows.Layer.W * thickness / ly);
        var fade = Math.Clamp((top - point.Y) / thickness, 0f, 1f);
        return 1f + (transmittance - 1f) * (rows.Field.W * fade);
    }

    /// <summary>
    /// The drift offset wrapped into one period of the field (<see cref="Period"/> × <paramref name="scale"/>), so a long
    /// session keeps float precision; the field is unchanged by the wrap.
    /// </summary>
    public static Vector2 WrapOffset(Vector2 offset, float scale)
    {
        var period = Period * MathF.Max(scale, 1f);
        return new Vector2(offset.X - period * MathF.Floor(offset.X / period), offset.Y - period * MathF.Floor(offset.Y / period));
    }
}

/// <summary>
/// The cloud rows of <see cref="FrameData"/> (ADR 0297, <c>include/frame.slang</c>), packed by
/// <see cref="SceneEnvironment.GetFrameEnvironment"/>. All zero when the world has no clouds: every cloud function then
/// returns before its noise.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CloudFrameData(
    Vector4 Layer,
    Vector4 Field,
    Vector4 Sun,
    Vector4 SunDirection,
    Vector4 Moon,
    Vector4 MoonDirection)
{
    /// <summary>Layer (base, thickness, coverage, density), field (offset xy, 1 / scale, shadow strength) and the lights.</summary>
    public bool Active => Layer.Z > 0f && Layer.W > 0f;
}
