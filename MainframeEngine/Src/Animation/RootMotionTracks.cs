using System.Numerics;

namespace MainframeEngine;

/// <summary>The tracks of a clip that move its root bone (ADR 0210), read as movement of the character instead. <c>default</c> moves nothing.</summary>
internal struct RootMotionTracks
{
    private readonly Position3DTrack? _position;
    private readonly Rotation3DTrack? _rotation;
    private readonly float _restYaw;
    private readonly float _fullYaw;
    private readonly double _length;
    private int _positionCursor = -1;
    private int _rotationCursor = -1;

    public RootMotionTracks(Position3DTrack? position, Rotation3DTrack? rotation, float restYaw, double length)
    {
        _position = position;
        _rotation = rotation;
        _restYaw = restYaw;
        _length = length;
        if (rotation is null)
            return;

        // The clip's whole turn is the sum of its turns from key to key, so a clip that turns more than half a circle loops right.
        var cursor = -1;
        var previous = YawAt(0, ref cursor);
        foreach (var time in rotation.Times)
        {
            if (time <= 0 || time >= length)
                continue;
            var yaw = YawAt(time, ref cursor);
            _fullYaw += WrapAngle(yaw - previous);
            previous = yaw;
        }

        _fullYaw += WrapAngle(YawAt(length, ref cursor) - previous);
    }

    /// <summary>
    /// Adds the motion of one stretch of clip time without a wrap: the turn, and the movement turned from the clip's facing at
    /// <paramref name="from"/> into the character's facing (its turn so far this update).
    /// </summary>
    public void Accumulate(double from, double to, bool vertical, ref Vector3 moves, ref float turns)
    {
        if (_position is null && _rotation is null)
            return;
        var yawFrom = 0f;
        var turn = 0f;
        if (_rotation is not null)
        {
            yawFrom = YawAt(from, ref _rotationCursor);
            if (from == 0 && to == _length)
                turn = _fullYaw;
            else if (from == _length && to == 0)
                turn = -_fullYaw;
            else
                turn = WrapAngle(YawAt(to, ref _rotationCursor) - yawFrom);
        }

        if (_position is not null)
        {
            var moved = _position.Sample(to, ref _positionCursor) - _position.Sample(from, ref _positionCursor);
            if (!vertical)
                moved.Y = 0f;
            moves += RotateY(moved, turns - yawFrom);
        }

        turns += turn;
    }

    // The clip's facing at a time: the bone's yaw relative to its rest.
    private readonly float YawAt(double time, ref int cursor) => WrapAngle(Yaw(_rotation!.Sample(time, ref cursor)) - _restYaw);

    /// <summary>The root bone's pose rotation without its turn: the yaw (twist about the parent's up axis) back at the rest's.</summary>
    public static Quaternion WithoutYaw(Quaternion rotation, float restYaw)
    {
        var turn = WrapAngle(Yaw(rotation) - restYaw);
        return turn == 0f ? rotation : Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -turn) * rotation);
    }

    /// <summary>The twist of <paramref name="rotation"/> about +Y, in radians (−π, π]; the same whichever side the swing is on.</summary>
    public static float Yaw(Quaternion rotation)
    {
        if (rotation.W < 0)
            rotation = -rotation;
        return rotation.Y == 0f && rotation.W == 0f ? 0f : WrapAngle(2f * MathF.Atan2(rotation.Y, rotation.W));
    }

    private static float WrapAngle(float radians)
    {
        if (radians > MathF.PI)
            radians -= MathF.Tau;
        else if (radians <= -MathF.PI)
            radians += MathF.Tau;
        return radians;
    }

    // Turns `v` by `radians` about +Y (counter-clockwise seen from above: +Z towards +X).
    private static Vector3 RotateY(Vector3 v, float radians)
    {
        if (radians == 0f)
            return v;
        var (sin, cos) = MathF.SinCos(radians);
        return new Vector3(cos * v.X + sin * v.Z, v.Y, cos * v.Z - sin * v.X);
    }
}
