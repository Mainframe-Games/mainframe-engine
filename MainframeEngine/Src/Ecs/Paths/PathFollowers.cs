using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Keeps an entity on a curve: what <see cref="PathFollow3D"/> is for a node, with the same rules. <see cref="PathFollowers"/>
/// advances <see cref="Progress"/> and writes the <see cref="LocalTransform"/>, so the curve is relative to the entity's
/// <see cref="Parent"/>, or to the world. See docs/navigation/paths.md#followers-as-entities. <c>default</c> has no curve: start from the constructor.
/// </summary>
/// <param name="curve">The curve, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="speed">Metres per second along it; 0 stays at <see cref="Progress"/>.</param>
[Component]
public struct PathFollower3D(ResourceHandle<Curve3D> curve, float speed)
{
    /// <summary>The curve.</summary>
    public ResourceHandle<Curve3D> Curve = curve;

    /// <summary>Metres along the curve.</summary>
    public float Progress;

    /// <summary>Metres per second along it; negative goes backwards.</summary>
    public float Speed = speed;

    /// <summary>Metres to its own right (X) and up (Y) of the curve.</summary>
    public Vector2 Offset;

    /// <summary>How it turns with the curve.</summary>
    public PathRotationMode RotationMode = PathRotationMode.XYZ;

    /// <summary>Goes on at the start after the end. A closed curve always does.</summary>
    public bool Loop = true;

    /// <summary>Without <see cref="Loop"/>: turns back at the ends instead of stopping.</summary>
    public bool PingPong;

    /// <summary>Smooth between the baked points instead of straight.</summary>
    public bool Cubic = true;

    /// <summary>Rolls with the curve's tilt in <see cref="PathRotationMode.XYZ"/> and <see cref="PathRotationMode.Oriented"/>.</summary>
    public bool Tilt = true;

    /// <summary>Moves on the fixed tick, before physics steps, instead of once a frame: for bodies.</summary>
    public bool FixedStep;

    /// <summary>No path yet.</summary>
    public PathFollower3D()
        : this(default(ResourceHandle<Curve3D>), 0f)
    {
    }

    /// <summary>What its last step came to: the loop, the end, or nothing.</summary>
    public PathStepEvent Event { readonly get; internal set; }

    internal float Direction = 1f;
    internal bool AtEnd;
}

/// <summary>Keeps an entity on a curve in 2D, by its <see cref="LocalTransform2D"/>: what <see cref="PathFollow2D"/> is for a node. As <see cref="PathFollower3D"/>, in pixels.</summary>
/// <param name="curve">The curve, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="speed">Pixels per second along it; 0 stays at <see cref="Progress"/>.</param>
[Component]
public struct PathFollower2D(ResourceHandle<Curve2D> curve, float speed)
{
    /// <summary>The curve.</summary>
    public ResourceHandle<Curve2D> Curve = curve;

    /// <summary>Pixels along the curve.</summary>
    public float Progress;

    /// <summary>Pixels per second along it; negative goes backwards.</summary>
    public float Speed = speed;

    /// <summary>Pixels along (X) and across (Y) the curve; the parent's own X and Y without <see cref="Rotates"/>.</summary>
    public Vector2 Offset;

    /// <summary>Turns with the curve, +X along it.</summary>
    public bool Rotates = true;

    /// <summary>Goes on at the start after the end. A closed curve always does.</summary>
    public bool Loop = true;

    /// <summary>Without <see cref="Loop"/>: turns back at the ends instead of stopping.</summary>
    public bool PingPong;

    /// <summary>Smooth between the baked points instead of straight.</summary>
    public bool Cubic = true;

    /// <summary>Moves on the fixed tick, before physics steps, instead of once a frame: for bodies.</summary>
    public bool FixedStep;

    /// <summary>No path yet.</summary>
    public PathFollower2D()
        : this(default(ResourceHandle<Curve2D>), 0f)
    {
    }

    /// <summary>What its last step came to: the loop, the end, or nothing.</summary>
    public PathStepEvent Event { readonly get; internal set; }

    internal float Direction = 1f;
    internal bool AtEnd;
}

/// <summary>
/// The systems that move <see cref="PathFollower3D"/>s and <see cref="PathFollower2D"/>s once a frame, or on the fixed tick those that say so. Add them with
/// <c>PathFollowers.AddSystems(tree.Schedules)</c>.
/// </summary>
public static partial class PathFollowers
{
    [System(Schedule.Update)]
    private static void Follow3D(ref LocalTransform transform, ref PathFollower3D follower, Res<ScheduleTime> time)
    {
        if (!follower.FixedStep)
            Advance(ref transform, ref follower, time.Value.Delta);
    }

    [System(Schedule.Update)]
    private static void Follow2D(ref LocalTransform2D transform, ref PathFollower2D follower, Res<ScheduleTime> time)
    {
        if (!follower.FixedStep)
            Advance(ref transform, ref follower, time.Value.Delta);
    }

    [System(Schedule.FixedUpdate)]
    private static void FollowFixed3D(ref LocalTransform transform, ref PathFollower3D follower, Res<ScheduleTime> time)
    {
        if (follower.FixedStep)
            Advance(ref transform, ref follower, time.Value.Delta);
    }

    [System(Schedule.FixedUpdate)]
    private static void FollowFixed2D(ref LocalTransform2D transform, ref PathFollower2D follower, Res<ScheduleTime> time)
    {
        if (follower.FixedStep)
            Advance(ref transform, ref follower, time.Value.Delta);
    }

    /// <summary>Moves a follower on by <paramref name="delta"/> seconds and places it. One without a curve, or on one without length, stays where it is.</summary>
    /// <param name="transform">The entity's transform.</param>
    /// <param name="follower">The follower.</param>
    /// <param name="delta">Seconds.</param>
    public static void Advance(ref LocalTransform transform, ref PathFollower3D follower, float delta)
    {
        follower.Event = PathStepEvent.None;
        if (follower.Curve.Value is not { } curve || curve.GetBakedLength() is not (> 0f and var length))
            return;
        var wrap = follower.Loop || curve.Closed;
        if (follower.Speed != 0f)
            follower.Event = PathMotion.Step(follower.Progress, follower.Speed, delta, length, wrap, follower.PingPong, ref follower.Direction, ref follower.AtEnd, out follower.Progress);
        follower.Progress = PathMotion.Constrain(follower.Progress, length, wrap);
        var basis = PathMotion.BasisOn(curve, follower.Progress, follower.RotationMode, follower.Tilt);
        transform.Translation = curve.SampleBaked(follower.Progress, follower.Cubic) + basis.X * follower.Offset.X + basis.Y * follower.Offset.Y;
        if (follower.RotationMode != PathRotationMode.None)
            transform.Rotation = Quaternion.Normalize(basis.GetRotation()); // as a node keeps it
    }

    /// <inheritdoc cref="Advance(ref LocalTransform, ref PathFollower3D, float)"/>
    public static void Advance(ref LocalTransform2D transform, ref PathFollower2D follower, float delta)
    {
        follower.Event = PathStepEvent.None;
        if (follower.Curve.Value is not { } curve || curve.GetBakedLength() is not (> 0f and var length))
            return;
        var wrap = follower.Loop || curve.Closed;
        if (follower.Speed != 0f)
            follower.Event = PathMotion.Step(follower.Progress, follower.Speed, delta, length, wrap, follower.PingPong, ref follower.Direction, ref follower.AtEnd, out follower.Progress);
        follower.Progress = PathMotion.Constrain(follower.Progress, length, wrap);
        var origin = curve.SampleBaked(follower.Progress, follower.Cubic);
        if (!follower.Rotates)
        {
            transform.Translation = origin + follower.Offset;
            return;
        }

        var x = curve.SampleBakedTangent(follower.Progress);
        transform.Translation = origin + x * follower.Offset.X + new Vector2(-x.Y, x.X) * follower.Offset.Y;
        transform.Rotation = MathF.Atan2(x.Y, x.X);
    }
}
