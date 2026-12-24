using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What the physics debug draw shows of a joint: its anchors, axes, limits, and where it is between them.</summary>
internal static class JointShapes3D
{
    /// <summary>One that holds its bodies.</summary>
    public static readonly Vector4 Holding = new(1f, 0.75f, 0.2f, 1f);

    /// <summary>One whose bodies are not where it lets them be.</summary>
    public static readonly Vector4 Stretched = new(1f, 0.25f, 0.2f, 1f);

    /// <summary>One that is broken, disabled or waits for its bodies.</summary>
    public static readonly Vector4 Inactive = new(0.55f, 0.55f, 0.6f, 1f);

    /// <summary>Adds the shape of <paramref name="joint"/> to <paramref name="lines"/>.</summary>
    /// <param name="lines">Where to.</param>
    /// <param name="joint">The joint.</param>
    /// <param name="axes">For <see cref="JointKind3D.Axes"/>.</param>
    /// <param name="frame">Its frame on the first body, in the world and unscaled.</param>
    /// <param name="anchorB">Its anchor on the second body, in the world.</param>
    /// <param name="turn">How the second body is turned against the first.</param>
    /// <param name="color">The colour.</param>
    public static void Draw(DebugLines lines, in BodyJoint3D joint, in JointAxes3D axes, in Transform3D frame, Vector3 anchorB, Quaternion turn, Vector4 color)
    {
        if (joint.Kind != JointKind3D.Slider)
            DrawAnchors(lines, frame, anchorB, color);
        switch (joint.Kind)
        {
            case JointKind3D.Pin:
                lines.AddSphere(frame, 0.08f, color);
                break;
            case JointKind3D.Hinge:
                DrawHinge(lines, joint.Axis, frame, JointMath.AngleAbout(turn, Vector3.UnitZ), color);
                break;
            case JointKind3D.Slider:
                DrawSlider(lines, joint.Axis, frame, Vector3.Dot(anchorB - frame.Origin, frame.Basis.X), color);
                break;
            case JointKind3D.Cone:
                DrawCone(lines, joint.Swing, joint.Twist, frame, color);
                break;
            case JointKind3D.Distance:
                if (joint.Axis.SpringFrequency > 0f) // a rope is the line between the anchors
                    DrawSpring(lines, frame.Origin, anchorB, color);
                break;
            case JointKind3D.Weld:
                lines.AddBox(frame, new Vector3(0.06f), color);
                break;
            default:
                DrawAxes(lines, axes, frame, JointMath.EulerXYZ(turn), color);
                break;
        }
    }

    private static void DrawHinge(DebugLines lines, in JointAxis axis, in Transform3D frame, float angle, Vector4 color)
    {
        lines.AddLine(frame, -Vector3.UnitZ * 0.3f, Vector3.UnitZ * 0.3f, color);
        const float radius = 0.2f;
        if (axis.Mode == JointAxisMode.Limited)
            DrawLimits(lines, axis, frame, Vector3.UnitX, Vector3.UnitY, radius, color);
        else
            lines.AddCircle(frame, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, radius, color);
        lines.AddLine(frame, Vector3.Zero, new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0) * radius * 1.3f, color);
    }

    private static void DrawSlider(DebugLines lines, in JointAxis axis, in Transform3D frame, float at, Vector4 color)
    {
        var limited = axis.Mode == JointAxisMode.Limited;
        var (lower, upper) = limited ? (MathF.Min(axis.Lower, axis.Upper), MathF.Max(axis.Lower, axis.Upper)) : (-0.5f, 0.5f);
        lines.AddLine(frame, Vector3.UnitX * lower, Vector3.UnitX * upper, color);
        if (limited)
        {
            lines.AddLine(frame, new Vector3(lower, -0.08f, 0), new Vector3(lower, 0.08f, 0), color);
            lines.AddLine(frame, new Vector3(upper, -0.08f, 0), new Vector3(upper, 0.08f, 0), color);
        }

        lines.AddBox(Transform3D.FromTrs(frame.TransformPoint(Vector3.UnitX * at), frame.Basis.GetRotation(), Vector3.One), new Vector3(0.04f), color);
    }

    private static void DrawCone(DebugLines lines, float swing, float twist, in Transform3D frame, Vector4 color)
    {
        const float length = 0.3f;
        lines.AddLine(frame, Vector3.Zero, Vector3.UnitX * length * 1.3f, color);
        var (sin, cos) = MathF.SinCos(MathF.Min(swing, MathF.PI / 2 - 0.05f));
        var rim = cos * length;
        var radius = sin * length;
        lines.AddCircle(frame, Vector3.UnitX * rim, Vector3.UnitY, Vector3.UnitZ, radius, color);
        lines.AddLine(frame, Vector3.Zero, new Vector3(rim, radius, 0), color);
        lines.AddLine(frame, Vector3.Zero, new Vector3(rim, -radius, 0), color);
        lines.AddLine(frame, Vector3.Zero, new Vector3(rim, 0, radius), color);
        lines.AddLine(frame, Vector3.Zero, new Vector3(rim, 0, -radius), color);
        if (twist < MathF.PI - 1e-3f)
            DrawArc(lines, frame, Vector3.UnitY, Vector3.UnitZ, length * 0.4f, -twist, twist, color);
    }

    // A zigzag from one anchor to the other.
    private static void DrawSpring(DebugLines lines, Vector3 a, Vector3 b, Vector4 color)
    {
        if (Vector3.DistanceSquared(a, b) <= 1e-6f)
            return;
        var axis = b - a;
        var side = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f * axis.Length() ? Vector3.UnitY : Vector3.UnitX);
        side = Vector3.Normalize(side) * 0.05f;
        const int turns = 8;
        var previous = a;
        for (var i = 1; i <= turns; i++)
        {
            var next = a + axis * ((i - 0.5f) / turns) + (i % 2 == 0 ? side : -side);
            lines.AddLine(previous, next, color);
            previous = next;
        }

        lines.AddLine(previous, b, color);
    }

    private static void DrawAxes(DebugLines lines, in JointAxes3D axes, in Transform3D frame, Vector3 angles, Vector4 color)
    {
        const float axisLength = 0.15f, tick = 0.03f, radius = 0.2f;
        for (var i = 0; i < 3; i++)
        {
            var axis = JointMath.Axis(i);
            var u = JointMath.Axis((i + 1) % 3);
            var v = JointMath.Axis((i + 2) % 3);
            lines.AddLine(frame, Vector3.Zero, axis * axisLength, color);
            var along = axes.Linear(i);
            if (along.Mode == JointAxisMode.Limited)
            {
                lines.AddLine(frame, axis * along.Lower, axis * along.Upper, color);
                lines.AddLine(frame, axis * along.Lower - u * tick, axis * along.Lower + u * tick, color);
                lines.AddLine(frame, axis * along.Upper - u * tick, axis * along.Upper + u * tick, color);
            }

            var about = axes.Angular(i);
            if (about.Mode != JointAxisMode.Limited)
                continue;
            DrawLimits(lines, about, frame, u, v, radius, color);
            lines.AddLine(frame, Vector3.Zero, (u * MathF.Cos(angles[i]) + v * MathF.Sin(angles[i])) * radius * 1.3f, color);
        }
    }

    // The arc between two angles, from u towards v, and its two ends.
    private static void DrawLimits(DebugLines lines, in JointAxis axis, in Transform3D frame, Vector3 u, Vector3 v, float radius, Vector4 color)
    {
        var (lower, upper) = (MathF.Min(axis.Lower, axis.Upper), MathF.Max(axis.Lower, axis.Upper));
        DrawArc(lines, frame, u, v, radius, lower, upper, color);
        lines.AddLine(frame, Vector3.Zero, (u * MathF.Cos(lower) + v * MathF.Sin(lower)) * radius, color);
        lines.AddLine(frame, Vector3.Zero, (u * MathF.Cos(upper) + v * MathF.Sin(upper)) * radius, color);
    }

    // Small crosses at both anchors, and a line between them when they are apart.
    private static void DrawAnchors(DebugLines lines, in Transform3D frame, Vector3 anchorB, Vector4 color)
    {
        const float size = 0.06f;
        var a = frame.Origin;
        lines.AddLine(a - Vector3.UnitX * size, a + Vector3.UnitX * size, color);
        lines.AddLine(a - Vector3.UnitY * size, a + Vector3.UnitY * size, color);
        lines.AddLine(a - Vector3.UnitZ * size, a + Vector3.UnitZ * size, color);
        if (Vector3.DistanceSquared(a, anchorB) <= 1e-6f)
            return;
        lines.AddLine(a, anchorB, color);
        lines.AddSphere(Transform3D.FromTrs(anchorB, Quaternion.Identity, Vector3.One), size * 0.5f, color);
    }

    private static void DrawArc(DebugLines lines, in Transform3D frame, Vector3 u, Vector3 v, float radius, float from, float to, Vector4 color)
    {
        var segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(to - from) / (MathF.Tau / 32)), 1, 32);
        var previous = frame.TransformPoint((u * MathF.Cos(from) + v * MathF.Sin(from)) * radius);
        for (var i = 1; i <= segments; i++)
        {
            var angle = from + (to - from) * i / segments;
            var next = frame.TransformPoint((u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius);
            lines.AddLine(previous, next, color);
            previous = next;
        }
    }

    /// <summary>Whether the bodies are more than 5 cm or 5° from where <paramref name="joint"/> lets them be.</summary>
    /// <param name="joint">The joint.</param>
    /// <param name="axes">For <see cref="JointKind3D.Axes"/>.</param>
    /// <param name="longest">The longest a <see cref="JointKind3D.Distance"/> gets.</param>
    /// <param name="offset">From the first anchor to the second, along the axes of the joint.</param>
    /// <param name="turn">How the second body is turned against the first.</param>
    public static bool IsStretched(in BodyJoint3D joint, in JointAxes3D axes, float longest, Vector3 offset, Quaternion turn)
    {
        const float slack = 0.05f;
        switch (joint.Kind)
        {
            case JointKind3D.Slider:
                return false;
            case JointKind3D.Distance:
                return offset.Length() > longest + slack;
            case JointKind3D.Axes:
                var angles = JointMath.EulerXYZ(turn);
                for (var i = 0; i < 3; i++)
                {
                    if (Excess(axes.Linear(i), offset[i]) > slack || Excess(axes.Angular(i), angles[i]) > float.DegreesToRadians(5f))
                        return true;
                }

                return false;
            default:
                return offset.LengthSquared() > slack * slack;
        }
    }

    /// <summary>From the origin of <paramref name="frame"/> to <paramref name="anchorB"/>, along its axes.</summary>
    /// <param name="frame">The joint's frame on the first body.</param>
    /// <param name="anchorB">Its anchor on the second body.</param>
    public static Vector3 Offset(in Transform3D frame, Vector3 anchorB) =>
        new(Vector3.Dot(anchorB - frame.Origin, frame.Basis.X), Vector3.Dot(anchorB - frame.Origin, frame.Basis.Y), Vector3.Dot(anchorB - frame.Origin, frame.Basis.Z));

    // How far a value is past what its axis allows.
    private static float Excess(in JointAxis axis, float value) => axis.Mode switch
    {
        JointAxisMode.Locked => MathF.Abs(value),
        JointAxisMode.Limited => MathF.Max(0f, MathF.Max(MathF.Min(axis.Lower, axis.Upper) - value, value - MathF.Max(axis.Lower, axis.Upper))),
        _ => 0f,
    };
}
