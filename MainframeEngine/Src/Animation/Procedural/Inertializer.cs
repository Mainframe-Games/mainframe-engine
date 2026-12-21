using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Inertialization (Bollo, GDC 2018) over a <see cref="HumanoidPose"/> (G1g.2): at a discrete switch (a start, a style, a
/// part handed to or from a clip), the difference between the pose that was showing and the new one becomes an offset that
/// <see cref="Apply"/> adds to the new pose and that decays to zero over <see cref="BlendTime"/>. Each channel (a joint
/// angle, a hips offset axis or angle) follows a quintic that starts at the offset with the old pose's velocity and ends
/// at rest, so the switch keeps position and velocity and needs no second pose. Allocates nothing after construction.
/// </summary>
public sealed class Inertializer
{
    private const int HipsChannels = 6;
    private const int Channels = HumanoidBones.Count * 3 + HipsChannels;

    // Per channel: the quintic x(t) = A t⁵ + B t⁴ + C t³ + a0/2 t² + v0 t + x0 for t < t1, then 0.
    private readonly float[] _x0 = new float[Channels];
    private readonly float[] _v0 = new float[Channels];
    private readonly float[] _a0 = new float[Channels];
    private readonly float[] _a = new float[Channels];
    private readonly float[] _b = new float[Channels];
    private readonly float[] _c = new float[Channels];
    private readonly float[] _t1 = new float[Channels];
    private float _time;
    private float _duration;
    private Vector3 _hipsAxis; // the hips' rotation offset turns about this canonical axis (channel H + 3, degrees)

    /// <param name="blendTime">Seconds for an offset to reach zero.</param>
    public Inertializer(float blendTime = 0.25f) => BlendTime = blendTime;

    /// <summary>Seconds for an offset to reach zero (at most; an offset already heading to zero can get there sooner).</summary>
    public float BlendTime
    {
        get;
        set => field = MathF.Max(value, 1e-3f);
    }

    /// <summary>An offset is still decaying.</summary>
    public bool IsActive => _time < _duration;

    /// <summary>Seconds since the last <see cref="Begin"/>.</summary>
    public float Elapsed => _time;

    /// <summary>
    /// Starts a switch to <paramref name="target"/> (the new pose, this frame) from <paramref name="source"/>, for the bones
    /// in <paramref name="mask"/> (bit per <see cref="HumanoidBone"/>; the hips bit covers the hips offset and angles).
    /// With <paramref name="previous"/> (the pose shown <paramref name="delta"/> before <paramref name="source"/>),
    /// <paramref name="source"/> is the pose shown last frame and is carried on by its velocity to this frame, so a switch
    /// that changes nothing leaves no offset; without it, <paramref name="source"/> is the pose to leave this frame, at rest.
    /// A switch during another restarts from the pose shown.
    /// </summary>
    public void Begin(HumanoidPose source, HumanoidPose? previous, HumanoidPose target, float delta, ulong mask = ulong.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var t1Max = BlendTime;
        _duration = 0f;
        _time = 0f;
        for (var b = 0; b < HumanoidBones.Count; b++)
        {
            var bone = (HumanoidBone)b;
            var on = (mask & (1UL << b)) != 0;
            var now = source[bone];
            var to = target[bone];
            var before = previous?[bone] ?? now;
            Channel(b * 3, on, now.Flex, before.Flex, to.Flex, delta, t1Max);
            Channel(b * 3 + 1, on, now.Abduct, before.Abduct, to.Abduct, delta, t1Max);
            Channel(b * 3 + 2, on, now.Twist, before.Twist, to.Twist, delta, t1Max);
        }

        var hipsOn = (mask & (1UL << (int)HumanoidBone.Hips)) != 0;
        var h = source.Hips;
        var hb = previous?.Hips ?? h;
        var ht = target.Hips;
        const int H = HumanoidBones.Count * 3;
        Channel(H, hipsOn, h.Offset.X, hb.Offset.X, ht.Offset.X, delta, t1Max, angle: false);
        Channel(H + 1, hipsOn, h.Offset.Y, hb.Offset.Y, ht.Offset.Y, delta, t1Max, angle: false);
        Channel(H + 2, hipsOn, h.Offset.Z, hb.Offset.Z, ht.Offset.Z, delta, t1Max, angle: false);
        // The hips' rotation as one turn about one axis, not yaw, pitch and roll apart: lying down the hips are near pitch
        // ±90°, where yaw and roll trade places and blending them apart swings the body round.
        var toInverse = Quaternion.Conjugate(HumanoidRig.HipsRotation(ht));
        var offset = TurnOf(HumanoidRig.HipsRotation(h) * toInverse);
        var offsetBefore = TurnOf(HumanoidRig.HipsRotation(hb) * toInverse);
        var angle = offset.Length();
        _hipsAxis = angle > 1e-6f ? offset / angle : Vector3.UnitY;
        Channel(H + 3, hipsOn, angle, Vector3.Dot(offsetBefore, _hipsAxis), 0f, delta, t1Max, angle: false);
        _t1[H + 4] = _t1[H + 5] = 0f;
    }

    // A rotation as its rotation vector (axis × degrees), the shorter way round.
    private static Vector3 TurnOf(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0f)
            q = Quaternion.Negate(q);
        var sin = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z);
        if (sin < 1e-7f)
            return Vector3.Zero;
        var degrees = 2f * MathF.Atan2(sin, q.W) * (180f / MathF.PI);
        return new Vector3(q.X, q.Y, q.Z) * (degrees / sin);
    }

    /// <summary>Moves the decay on by <paramref name="delta"/> seconds.</summary>
    public void Advance(float delta)
    {
        if (IsActive)
            _time = MathF.Min(_time + MathF.Max(delta, 0f), _duration);
    }

    /// <summary>Adds the offsets left at this time to <paramref name="pose"/> (only the bones the switch covered).</summary>
    public void Apply(HumanoidPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!IsActive)
            return;
        for (var b = 0; b < HumanoidBones.Count; b++)
        {
            var i = b * 3;
            if (_t1[i] <= 0f && _t1[i + 1] <= 0f && _t1[i + 2] <= 0f)
                continue;
            var bone = (HumanoidBone)b;
            var angles = pose[bone];
            pose[bone] = new JointAngles(angles.Flex + Offset(i), angles.Abduct + Offset(i + 1), angles.Twist + Offset(i + 2));
        }

        const int H = HumanoidBones.Count * 3;
        var hips = pose.Hips;
        var turn = Offset(H + 3);
        var (yaw, pitch, roll) = (hips.Yaw, hips.Pitch, hips.Roll);
        if (turn != 0f)
            (yaw, pitch, roll) = HumanoidRig.HipsAnglesOf(
                Quaternion.CreateFromAxisAngle(_hipsAxis, turn * (MathF.PI / 180f)) * HumanoidRig.HipsRotation(hips));
        pose.Hips = new HipsPose(hips.Offset + new Vector3(Offset(H), Offset(H + 1), Offset(H + 2)), yaw, pitch, roll);
    }

    /// <summary>Drops any offset.</summary>
    public void Clear()
    {
        _time = 0f;
        _duration = 0f;
        Array.Clear(_t1);
    }

    /// <summary>A channel's offset now (for tests): joint <paramref name="bone"/>'s component.</summary>
    public float OffsetOf(HumanoidBone bone, JointComponent component) =>
        IsActive ? Offset((int)bone * 3 + component switch { JointComponent.Flex => 0, JointComponent.Abduct => 1, _ => 2 }) : 0f;

    private float Offset(int i)
    {
        var t1 = _t1[i];
        if (t1 <= 0f)
            return 0f;
        var t = _time;
        if (t >= t1)
            return 0f;
        var t2 = t * t;
        var t3 = t2 * t;
        return _a[i] * t3 * t2 + _b[i] * t2 * t2 + _c[i] * t3 + 0.5f * _a0[i] * t2 + _v0[i] * t + _x0[i];
    }

    // Bollo's quintic: x0 the offset, v0 its velocity (the source's motion; never away from zero), a0 the acceleration
    // that stops it at t1 without overshoot.
    private void Channel(int i, bool on, float now, float before, float to, float delta, float t1, bool angle = true)
    {
        var v0 = on && delta > 0f ? Difference(now, before, angle) / delta : 0f;
        var x0 = on ? Difference(now, to, angle) + v0 * delta : 0f;
        if (MathF.Abs(x0) < 1e-4f)
        {
            _t1[i] = 0f;
            return;
        }

        // Work on a positive offset.
        var sign = MathF.Sign(x0);
        x0 *= sign;
        v0 *= sign;
        if (v0 > 0f)
            v0 = 0f; // moving away: start at rest rather than overshoot further
        if (v0 < 0f)
            t1 = MathF.Min(t1, -5f * x0 / v0);
        var a0 = MathF.Max(0f, (-8f * v0 * t1 - 20f * x0) / (t1 * t1));
        var t1Sq = t1 * t1;
        var t1Cu = t1Sq * t1;
        _a[i] = sign * -(a0 * t1Sq + 6f * v0 * t1 + 12f * x0) / (2f * t1Cu * t1Sq);
        _b[i] = sign * (3f * a0 * t1Sq + 16f * v0 * t1 + 30f * x0) / (2f * t1Sq * t1Sq);
        _c[i] = sign * -(3f * a0 * t1Sq + 12f * v0 * t1 + 20f * x0) / (2f * t1Cu);
        _x0[i] = sign * x0;
        _v0[i] = sign * v0;
        _a0[i] = sign * a0;
        _t1[i] = t1;
        _duration = MathF.Max(_duration, t1);
    }

    private static float Difference(float a, float b, bool angle)
    {
        var d = a - b;
        if (!angle)
            return d;
        d %= 360f;
        return d > 180f ? d - 360f : d < -180f ? d + 360f : d;
    }
}
