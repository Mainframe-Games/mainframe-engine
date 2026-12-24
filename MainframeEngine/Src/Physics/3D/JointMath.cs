using System.Numerics;

namespace MainframeEngine;

/// <summary>Rotations of joints.</summary>
internal static class JointMath
{
    /// <summary>The unit vector of axis <paramref name="index"/> (0 = X, 1 = Y, 2 = Z).</summary>
    public static Vector3 Axis(int index) => index switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };

    /// <summary>
    /// The XYZ Euler angles (radians) of <paramref name="relative"/>, the rotation of frame B in frame A: the rotation is
    /// <c>Rx(x)·Ry(y)·Rz(z)</c> acting on column vectors. Y is in −π/2…π/2.
    /// </summary>
    public static Vector3 EulerXYZ(Quaternion relative)
    {
        var (x, y, z, w) = (relative.X, relative.Y, relative.Z, relative.W);
        var m00 = 1f - 2f * (y * y + z * z);
        var m01 = 2f * (x * y - w * z);
        var m02 = 2f * (x * z + w * y);
        var m10 = 2f * (x * y + w * z);
        var m11 = 1f - 2f * (x * x + z * z);
        var m12 = 2f * (y * z - w * x);
        var m22 = 1f - 2f * (x * x + y * y);
        if (m02 < 1f)
        {
            if (m02 > -1f)
                return new Vector3(MathF.Atan2(-m12, m22), MathF.Asin(m02), MathF.Atan2(-m01, m00));
            return new Vector3(-MathF.Atan2(m10, m11), -MathF.PI / 2f, 0f);
        }

        return new Vector3(MathF.Atan2(m10, m11), MathF.PI / 2f, 0f);
    }

    /// <summary>The rotation of frame B in frame A.</summary>
    public static Quaternion Relative(Quaternion frameA, Quaternion frameB) => Quaternion.Normalize(Quaternion.Conjugate(frameA) * frameB);

    /// <summary>The angle between the X axes of two frames, from the rotation of one in the other.</summary>
    public static float Swing(Quaternion relative)
    {
        var axis = Vector3.Transform(Vector3.UnitX, relative);
        return MathF.Atan2(MathF.Sqrt(axis.Y * axis.Y + axis.Z * axis.Z), axis.X);
    }

    /// <summary>The angle (−π…π) about <paramref name="axis"/> of <paramref name="rotation"/>, whatever else it turns.</summary>
    public static float AngleAbout(Quaternion rotation, Vector3 axis)
    {
        var angle = 2f * MathF.Atan2(Vector3.Dot(new Vector3(rotation.X, rotation.Y, rotation.Z), axis), rotation.W);
        return angle > MathF.PI ? angle - MathF.Tau : angle < -MathF.PI ? angle + MathF.Tau : angle;
    }

    /// <summary>The angle between <paramref name="current"/> and <paramref name="target"/> in radians, at most π.</summary>
    public static float AngleBetween(Quaternion current, Quaternion target)
    {
        var turn = Quaternion.Normalize(target * Quaternion.Conjugate(current));
        return 2f * MathF.Atan2(new Vector3(turn.X, turn.Y, turn.Z).Length(), MathF.Abs(turn.W));
    }
}
