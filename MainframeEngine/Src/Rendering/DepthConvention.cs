using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The main views' depth convention (ADR 0288): reversed depth, 1 at the near plane and 0 at the far plane, cleared to
/// 0 and tested with <see cref="Closer"/>. Every main-view clear, compare op, bias and projection goes through here, and
/// shaders through <c>include/depth.slang</c>, so nothing else spells the convention out. Shadow maps keep standard
/// depth (<c>Src/Rendering/Shadows/</c>).
/// </summary>
internal static class DepthConvention
{
    /// <summary>The depth of the near plane.</summary>
    public const float Near = 1f;

    /// <summary>The depth of the far plane, and the clear value: what a pixel nothing was drawn on holds.</summary>
    public const float Far = 0f;

    /// <summary>The test that passes a fragment closer to the camera than what is there.</summary>
    public const CompareOp Closer = CompareOp.Greater;

    /// <summary>The test that also passes a fragment at the same depth (a second pass over prepassed depth, lines).</summary>
    public const CompareOp CloserOrEqual = CompareOp.GreaterOrEqual;

    /// <summary>The depth clear for a main-view pass.</summary>
    public static ClearDepthStencilValue Clear => new(Far, 0);

    /// <summary>The sign of a depth bias that pulls towards the camera (positive: closer is greater).</summary>
    public const float TowardsCamera = 1f;

    /// <summary>
    /// A perspective projection with reversed depth. Its two depth terms are worked out for themselves: taken as 1 minus the standard ones
    /// (<see cref="Reverse"/>) they lose all their digits once the far plane is some million times as far as the near one, and everything is then
    /// at depth 0 or beyond the far plane.
    /// </summary>
    /// <param name="fieldOfView">The vertical field of view, in radians.</param>
    /// <param name="aspect">Width over height.</param>
    /// <param name="near">The near plane, in metres.</param>
    /// <param name="far">The far plane, in metres; infinity for none.</param>
    public static Matrix4x4 Perspective(float fieldOfView, float aspect, float near, float far)
    {
        var m = Matrix4x4.CreatePerspectiveFieldOfView(fieldOfView, aspect, near, far);
        var ratio = near / ((double)far - near); // 0 when the far plane is at infinity
        m.M33 = (float)ratio;
        m.M43 = (float)(near * (1.0 + ratio));
        return m;
    }

    /// <summary>
    /// <paramref name="standard"/> (a System.Numerics projection: near → 0, far → 1) with its depth reversed: clip z
    /// becomes w − z, so near → 1 and far → 0. Works for perspective and orthographic projections.
    /// </summary>
    public static Matrix4x4 Reverse(in Matrix4x4 standard)
    {
        var m = standard;
        m.M13 = standard.M14 - standard.M13;
        m.M23 = standard.M24 - standard.M23;
        m.M33 = standard.M34 - standard.M33;
        m.M43 = standard.M44 - standard.M43;
        return m;
    }
}
