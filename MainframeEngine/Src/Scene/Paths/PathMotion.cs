using System.Numerics;

namespace MainframeEngine;

/// <summary>What a follower's step along its path came to.</summary>
public enum PathStepEvent : byte
{
    /// <summary>Nothing: it is on its way, or it stands.</summary>
    None,

    /// <summary>It passed the end, or the start, and went on at the other.</summary>
    Looped,

    /// <summary>It reached an end and stopped or turned back.</summary>
    EndReached,
}

/// <summary>
/// The progress rules <see cref="Ecs.PathFollower3D"/> and <see cref="Ecs.PathFollower2D"/> share (G13): wrap or clamp a progress,
/// and advance it by a speed with loop, stop and ping-pong.
/// </summary>
internal static class PathMotion
{
    /// <summary><paramref name="value"/> on a curve of <paramref name="length"/>: wrapped when <paramref name="wrap"/>, else clamped (0 when not finite; unchanged without length).</summary>
    public static float Constrain(float value, float length, bool wrap)
    {
        if (!float.IsFinite(value))
            return 0f;
        if (length <= 0)
            return value;
        if (wrap)
        {
            var wrapped = value % length;
            return wrapped < 0 ? wrapped + length : wrapped;
        }

        return Math.Clamp(value, 0f, length);
    }

    /// <summary>
    /// Advances <paramref name="progress"/> by <paramref name="speed"/> × <paramref name="direction"/> ×
    /// <paramref name="delta"/> into <paramref name="next"/> (still to be constrained): past an end it loops when
    /// <paramref name="wrap"/>, turns back when <paramref name="pingPong"/> (flipping <paramref name="direction"/>), else
    /// stops; <paramref name="atEnd"/> keeps a stop from reporting twice.
    /// </summary>
    public static PathStepEvent Step(float progress, float speed, double delta, float length, bool wrap, bool pingPong,
        ref float direction, ref bool atEnd, out float next)
    {
        next = progress + speed * direction * (float)delta;
        if (wrap)
            return next >= length || next < 0 ? PathStepEvent.Looped : PathStepEvent.None;

        if (next > length || next < 0)
        {
            if (pingPong)
            {
                next = next > length ? 2 * length - next : -next;
                direction = -direction;
                return PathStepEvent.EndReached;
            }

            if (!atEnd)
            {
                atEnd = true;
                return PathStepEvent.EndReached;
            }

            return PathStepEvent.None;
        }

        atEnd = false;
        return PathStepEvent.None;
    }

    /// <summary>How a follower stands at <paramref name="offset"/>: <c>-Z</c> along the curve, as <paramref name="mode"/> says.</summary>
    public static Basis BasisOn(Curve3D curve, float offset, PathRotationMode mode, bool tilted)
    {
        var tangent = curve.SampleBakedTangent(offset);
        var tilt = tilted ? curve.SampleBakedTilt(offset) : 0f;
        switch (mode)
        {
            case PathRotationMode.Y:
                var flat = new Vector3(tangent.X, 0, tangent.Z);
                return flat.LengthSquared() > 1e-12f ? Transform3D.BasisLookingAlong(flat, Vector3.UnitY) : Basis.Identity;
            case PathRotationMode.Oriented when curve.UpVectorEnabled:
                var z = -tangent;
                var y = curve.SampleBakedUpVector(offset);
                return Roll(new Basis(Vector3.Cross(y, z), y, z), tangent, tilt);
            case PathRotationMode.XYZ or PathRotationMode.Oriented:
                return Roll(Transform3D.BasisLookingAlong(tangent, Vector3.UnitY), tangent, tilt);
            default: // None (offsets use the XY frame) and XY
                return Transform3D.BasisLookingAlong(tangent, Vector3.UnitY);
        }
    }

    private static Basis Roll(Basis basis, Vector3 axis, float angle)
    {
        if (angle == 0)
            return basis;
        var roll = Quaternion.CreateFromAxisAngle(axis, angle);
        return new Basis(Vector3.Transform(basis.X, roll), Vector3.Transform(basis.Y, roll), basis.Z);
    }
}
