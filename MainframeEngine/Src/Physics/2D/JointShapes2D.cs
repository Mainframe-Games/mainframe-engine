using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What the physics debug draw shows of a joint in 2D, as <see cref="JointShapes3D"/>.</summary>
internal static class JointShapes2D
{
    /// <summary>Adds the shape of <paramref name="joint"/> to <paramref name="lines"/>.</summary>
    /// <param name="lines">Where to.</param>
    /// <param name="joint">The joint.</param>
    /// <param name="pull">For <see cref="JointKind2D.Pull"/>.</param>
    /// <param name="frame">Its frame on the first body (px), with the axis along X.</param>
    /// <param name="anchorB">Its anchor on the second body (px).</param>
    /// <param name="angle">How far the second body is turned against the first.</param>
    /// <param name="color">The colour.</param>
    public static void Draw(DebugLines lines, in BodyJoint2D joint, in JointPull2D pull, in Transform2D frame, Vector2 anchorB, float angle, Vector4 color)
    {
        var a = AnchorA(joint, pull, frame);
        lines.AddLine2D(Transform2D.Identity, a, anchorB, color);
        lines.AddCircle2D(Transform2D.Identity, a, 3f, color);
        lines.AddCircle2D(Transform2D.Identity, anchorB, 3f, color);
        var along = Vector2.Dot(anchorB - frame.Origin, frame.X);
        switch (joint.Kind)
        {
            case JointKind2D.Pin:
                DrawPin(lines, joint.Axis, frame, angle, color);
                break;
            case JointKind2D.Slider:
                DrawTrack(lines, joint.Axis, frame, 25f, along, color);
                break;
            case JointKind2D.Wheel:
                DrawTrack(lines, joint.Axis, frame, 10f, along, color);
                break;
            case JointKind2D.Groove:
                DrawTrack(lines, JointAxis.Between(0f, joint.Axis.Upper), frame, 0f, 0f, color);
                break;
            case JointKind2D.Weld:
                DrawCross(lines, frame, 5f, color);
                break;
            case JointKind2D.Pull:
                var target = frame * Transform2D.FromTrs(pull.Offset, pull.Angle, Vector2.One);
                DrawCross(lines, target, 6f, color);
                lines.AddLine2D(target, Vector2.Zero, new Vector2(10, 0), color); // how it is turned
                break;
        }
    }

    /// <summary>Whether the bodies are more than 5 px from where <paramref name="joint"/> lets them be.</summary>
    /// <param name="joint">The joint.</param>
    /// <param name="pull">For <see cref="JointKind2D.Pull"/>.</param>
    /// <param name="longest">The longest a <see cref="JointKind2D.Spring"/> gets (px).</param>
    /// <param name="frame">Its frame on the first body (px).</param>
    /// <param name="anchorB">Its anchor on the second body (px).</param>
    public static bool IsStretched(in BodyJoint2D joint, in JointPull2D pull, float longest, in Transform2D frame, Vector2 anchorB)
    {
        var allowed = joint.Kind switch
        {
            JointKind2D.Slider or JointKind2D.Wheel => float.PositiveInfinity,
            JointKind2D.Spring => longest,
            JointKind2D.Groove => joint.Axis.Upper,
            _ => 0f,
        };
        return Vector2.Distance(AnchorA(joint, pull, frame), anchorB) > allowed + 5f;
    }

    // A pull holds the second body at its target.
    private static Vector2 AnchorA(in BodyJoint2D joint, in JointPull2D pull, in Transform2D frame) =>
        joint.Kind == JointKind2D.Pull ? frame.TransformPoint(pull.Offset) : frame.Origin;

    private static void DrawPin(DebugLines lines, in JointAxis axis, in Transform2D frame, float angle, Vector4 color)
    {
        const float radius = 10f;
        if (axis.Mode == JointAxisMode.Limited)
        {
            var (lower, upper) = (MathF.Min(axis.Lower, axis.Upper), MathF.Max(axis.Lower, axis.Upper));
            DrawArc(lines, frame, radius, lower, upper, color);
            lines.AddLine2D(frame, Vector2.Zero, new Vector2(MathF.Cos(lower), MathF.Sin(lower)) * radius, color);
            lines.AddLine2D(frame, Vector2.Zero, new Vector2(MathF.Cos(upper), MathF.Sin(upper)) * radius, color);
        }

        lines.AddLine2D(frame, Vector2.Zero, new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius * 1.4f, color);
    }

    // A line along the axis, with ticks at its limits, and a mark where the second body is.
    private static void DrawTrack(DebugLines lines, in JointAxis axis, in Transform2D frame, float free, float at, Vector4 color)
    {
        var limited = axis.Mode == JointAxisMode.Limited;
        var (lower, upper) = limited ? (MathF.Min(axis.Lower, axis.Upper), MathF.Max(axis.Lower, axis.Upper)) : (-free, free);
        lines.AddLine2D(frame, new Vector2(lower, 0), new Vector2(upper, 0), color);
        if (limited)
        {
            lines.AddLine2D(frame, new Vector2(lower, -5), new Vector2(lower, 5), color);
            lines.AddLine2D(frame, new Vector2(upper, -5), new Vector2(upper, 5), color);
        }

        lines.AddCircle2D(frame, new Vector2(at, 0), 3f, color);
    }

    private static void DrawCross(DebugLines lines, in Transform2D frame, float size, Vector4 color)
    {
        lines.AddLine2D(frame, new Vector2(-size, -size), new Vector2(size, size), color);
        lines.AddLine2D(frame, new Vector2(-size, size), new Vector2(size, -size), color);
    }

    private static void DrawArc(DebugLines lines, in Transform2D frame, float radius, float from, float to, Vector4 color)
    {
        var segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(to - from) / (MathF.Tau / 32)), 1, 32);
        var previous = new Vector2(MathF.Cos(from), MathF.Sin(from)) * radius;
        for (var i = 1; i <= segments; i++)
        {
            var angle = from + (to - from) * i / segments;
            var next = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            lines.AddLine2D(frame, previous, next, color);
            previous = next;
        }
    }
}
