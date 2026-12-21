using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// sRGB ↔ linear conversions (IEC 61966-2-1), matching <c>include/common.slang</c>. The engine lights and blends in
/// linear space; colours authored by people (pickers, <see cref="System.Drawing.Color"/>, light and sky colours)
/// are sRGB and are converted once, where they enter the pipeline. See docs/rendering/color-pipeline.md.
/// </summary>
public static class ColorSpace
{
    /// <summary>One sRGB-encoded channel (0..1) to linear.</summary>
    public static float SrgbToLinear(float c)
    {
        if (c <= 0f) return 0f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    /// <summary>One linear channel to sRGB encoding (clamped at 0; values above 1 extrapolate).</summary>
    public static float LinearToSrgb(float c)
    {
        if (c <= 0f) return 0f;
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
    }

    /// <summary>An sRGB colour to linear (per channel).</summary>
    public static Vector3 SrgbToLinear(Vector3 c) => new(SrgbToLinear(c.X), SrgbToLinear(c.Y), SrgbToLinear(c.Z));

    /// <summary>An sRGB colour to linear; alpha is already linear and is kept.</summary>
    public static Vector4 SrgbToLinear(Vector4 c) => new(SrgbToLinear(c.X), SrgbToLinear(c.Y), SrgbToLinear(c.Z), c.W);

    /// <summary>A linear colour to sRGB encoding (per channel).</summary>
    public static Vector3 LinearToSrgb(Vector3 c) => new(LinearToSrgb(c.X), LinearToSrgb(c.Y), LinearToSrgb(c.Z));

    /// <summary>
    /// The ACES filmic tonemap used by the renderer (Stephen Hill's fit of the RRT + sRGB ODT, applied in linear
    /// Rec.709) for one linear RGB colour; output is linear display-referred in [0, 1]. Mirrors <c>Tonemap.vk.frag</c>;
    /// exposed for tests and tools.
    /// </summary>
    public static Vector3 AcesFitted(Vector3 color)
    {
        // Input: sRGB/Rec.709 → ACES AP1 with the RRT saturation folded in (rows of Hill's ACESInputMat).
        var v = new Vector3(
            0.59719f * color.X + 0.35458f * color.Y + 0.04823f * color.Z,
            0.07600f * color.X + 0.90834f * color.Y + 0.01566f * color.Z,
            0.02840f * color.X + 0.13383f * color.Y + 0.83777f * color.Z);

        var a = v * (v + new Vector3(0.0245786f)) - new Vector3(0.000090537f);
        var b = v * (0.983729f * v + new Vector3(0.4329510f)) + new Vector3(0.238081f);
        v = a / b;

        // Output: ODT → Rec.709 (rows of ACESOutputMat).
        var o = new Vector3(
            1.60475f * v.X - 0.53108f * v.Y - 0.07367f * v.Z,
            -0.10208f * v.X + 1.10813f * v.Y - 0.00605f * v.Z,
            -0.00327f * v.X - 0.07276f * v.Y + 1.07602f * v.Z);
        return Vector3.Clamp(o, Vector3.Zero, Vector3.One);
    }
    // ACEScct (Academy S-2016-001): a pure log2 curve with a linear toe below 2^-7.
    private const float CctLinearSlope = 10.5402377416545f;
    private const float CctLinearOffset = 0.0729055341958355f;
    private const float CctToeLinear = 0.0078125f;    // 2^-7
    private const float CctToeEncoded = 0.155251141552511f; // the curve at 2^-7
    private const float CctMaxEncoded = 1.46799631204472f;  // the curve at 65504 (half's largest)

    /// <summary>
    /// The ACEScct encoding of one linear value (S-2016-001, the scene-log LUT's shaper, #307): <c>(log2(x) + 9.72) /
    /// 17.52</c> above 2^-7, a straight toe below it. Middle grey 0.18 encodes to 0.4136; 0–1 covers about −0.0069 to 222.9.
    /// Mirrors <c>Post/TonemapPost.vk.frag</c>.
    /// </summary>
    public static float LinearToAcesCct(float x) =>
        x <= CctToeLinear ? CctLinearSlope * x + CctLinearOffset : (MathF.Log2(x) + 9.72f) / 17.52f;

    /// <summary>The inverse of <see cref="LinearToAcesCct(float)"/>, capped at 65504.</summary>
    public static float AcesCctToLinear(float c) =>
        c <= CctToeEncoded ? (c - CctLinearOffset) / CctLinearSlope
        : c < CctMaxEncoded ? MathF.Pow(2f, c * 17.52f - 9.72f)
        : 65504f;

    /// <summary>Linear Rec.709/sRGB primaries (D65) → ACES AP1 (ACEScg, Bradford-adapted to the ACES white).</summary>
    public static Vector3 Rec709ToAp1(Vector3 c) => new(
        0.6130974024f * c.X + 0.3395231462f * c.Y + 0.0473794514f * c.Z,
        0.0701937225f * c.X + 0.9163538791f * c.Y + 0.0134523985f * c.Z,
        0.0206155929f * c.X + 0.1095697729f * c.Y + 0.8698146342f * c.Z);

    /// <summary>ACES AP1 → linear Rec.709/sRGB primaries (the inverse of <see cref="Rec709ToAp1"/>).</summary>
    public static Vector3 Ap1ToRec709(Vector3 c) => new(
        1.7050509927f * c.X - 0.6217921207f * c.Y - 0.0832588720f * c.Z,
        -0.1302564175f * c.X + 1.1408047366f * c.Y - 0.0105483191f * c.Z,
        -0.0240033568f * c.X - 0.1289689761f * c.Y + 1.1529723329f * c.Z);

    /// <summary>
    /// Scene-linear Rec.709 → ACEScct (AP1 primaries, then <see cref="LinearToAcesCct(float)"/> per channel): the
    /// coordinates a <see cref="LutSpace.SceneLog"/> LUT is indexed by. Build such a LUT from a grade written in linear
    /// terms with <c>CubeLut.FromFunction(33, c =&gt; ColorSpace.LinearToAcesCct(grade(ColorSpace.AcesCctToLinear(c))))</c>.
    /// </summary>
    public static Vector3 LinearToAcesCct(Vector3 linearRec709)
    {
        var ap1 = Rec709ToAp1(linearRec709);
        return new Vector3(LinearToAcesCct(ap1.X), LinearToAcesCct(ap1.Y), LinearToAcesCct(ap1.Z));
    }

    /// <summary>ACEScct → scene-linear Rec.709 (the inverse of <see cref="LinearToAcesCct(Vector3)"/>).</summary>
    public static Vector3 AcesCctToLinear(Vector3 cct) =>
        Ap1ToRec709(new Vector3(AcesCctToLinear(cct.X), AcesCctToLinear(cct.Y), AcesCctToLinear(cct.Z)));
}
