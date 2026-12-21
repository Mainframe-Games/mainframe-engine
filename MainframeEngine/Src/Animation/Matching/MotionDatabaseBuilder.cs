using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Builds a <see cref="MotionDatabase"/> (G1g.4) from clips on a skeleton rig: each clip is sampled at
/// <see cref="FrameRate"/>, read back as canonical poses (optionally mirrored left to right), and its feet, hips, root and
/// foot contacts measured on the rig to compute the <see cref="MotionFeatures"/>; <see cref="Build"/> normalises them over
/// everything added. Clips with root motion (<see cref="PoseRootMode.Motion"/>: <c>mfe anim gait</c>, <c>mfe anim bake</c>)
/// give the trajectory; an in-place clip has none. It poses the rig's skeleton: use one that is not playing. It allocates:
/// it is for tools and tests.
/// </summary>
public sealed class MotionDatabaseBuilder
{
    private readonly HumanoidRig _rig;
    private readonly Skeleton3D _skeleton;
    private readonly NodePath _skeletonPath;
    private readonly List<MotionClip> _clips = [];
    private readonly List<float> _poses = [];
    private readonly List<float> _raw = [];
    private readonly List<byte> _contacts = [];
    private readonly HumanoidPose _pose = new();
    private readonly HumanoidPose _mirrored = new();

    /// <param name="rig">A rig on a skeleton (the clips' bone tracks target it).</param>
    /// <param name="skeletonPath">The clips' track path to the skeleton.</param>
    public MotionDatabaseBuilder(HumanoidRig rig, NodePath skeletonPath)
    {
        ArgumentNullException.ThrowIfNull(rig);
        if (rig.JointsRoot is not null)
            throw new ArgumentException("A motion database is built on a skeleton rig.", nameof(rig));
        _rig = rig;
        _skeleton = rig.Skeleton;
        _skeletonPath = skeletonPath;
    }

    /// <summary>Frames per second the clips are sampled at.</summary>
    public float FrameRate { get; init; } = 60f;

    /// <summary>The features' weights.</summary>
    public MotionFeatureWeights Weights { get; init; } = MotionFeatureWeights.Default;

    /// <summary>A foot slower than this (m/s, horizontal) and within <see cref="ContactHeight"/> of its lowest is planted.</summary>
    public float ContactSpeed { get; init; } = 0.35f;

    /// <summary>How far above its lowest point in the clip (m) a foot can be and still be planted.</summary>
    public float ContactHeight { get; init; } = 0.06f;

    /// <summary>Seconds either side the root (the hips on the ground) is averaged over.</summary>
    public float RootSmoothing { get; init; } = 0.5f;

    /// <summary>Frames added so far.</summary>
    public int FrameCount => _contacts.Count;

    /// <summary>The clips added so far.</summary>
    public IReadOnlyList<MotionClip> Clips => _clips;

    /// <summary>Samples <paramref name="clip"/> and adds its frames, tagged <paramref name="tag"/> (default: its name).</summary>
    public MotionClip Add(Animation clip, string? tag = null, bool mirror = false)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var frames = Math.Max(2, (int)MathF.Floor(clip.Length * FrameRate + 1e-3f) + 1);
        var roots = new Vector2[frames];
        var yaws = new float[frames];
        var left = new Vector3[frames];
        var right = new Vector3[frames];
        var hips = new Vector3[frames];
        var leftToes = new Vector3[frames];
        var rightToes = new Vector3[frames];
        var leftToesBone = _rig.GetRigBone(HumanoidBone.LeftToes);
        var rightToesBone = _rig.GetRigBone(HumanoidBone.RightToes);
        var leftFoot = _rig.GetRigBone(HumanoidBone.LeftFoot);
        var rightFoot = _rig.GetRigBone(HumanoidBone.RightFoot);
        var hipsBone = _rig.GetRigBone(HumanoidBone.Hips);
        var start = _contacts.Count;
        for (var f = 0; f < frames; f++)
        {
            _skeleton.ResetBonePoses();
            ClipSampler.Apply(clip, _skeleton, _skeletonPath, Math.Min(f / FrameRate, clip.Length));
            _rig.ReadPose(_pose);
            if (mirror)
                Mirror(_pose, _mirrored);
            var pose = mirror ? _mirrored : _pose;
            // The pose as the database stores it, on the rig: what a player of it would show.
            _rig.ApplyPose(pose);
            left[f] = _rig.ToCharacterSpace(_rig.GetJointGlobalPose(leftFoot).Origin);
            right[f] = _rig.ToCharacterSpace(_rig.GetJointGlobalPose(rightFoot).Origin);
            hips[f] = _rig.ToCharacterSpace(_rig.GetJointGlobalPose(hipsBone).Origin);
            leftToes[f] = leftToesBone >= 0 ? _rig.ToCharacterSpace(_rig.GetJointGlobalPose(leftToesBone).Origin) : left[f];
            rightToes[f] = rightToesBone >= 0 ? _rig.ToCharacterSpace(_rig.GetJointGlobalPose(rightToesBone).Origin) : right[f];
            roots[f] = new Vector2(hips[f].X, hips[f].Z);
            yaws[f] = pose.Hips.Yaw;
            Store(pose);
        }

        // Yaws unwrapped, so the future facing turns the short way. The root is the hips smoothed over RootSmoothing: the
        // pelvis sways and turns with every step, which is not where the character is going.
        for (var f = 1; f < frames; f++)
            yaws[f] = yaws[f - 1] + Mathf.Wrap(yaws[f] - yaws[f - 1], -180f, 180f);
        Smooth(roots, (int)MathF.Round(RootSmoothing * FrameRate));
        Smooth(yaws, (int)MathF.Round(RootSmoothing * FrameRate));

        Span<float> raw = stackalloc float[MotionFeatures.Count];
        var lowest = new[] { Lowest(left), Lowest(leftToes), Lowest(right), Lowest(rightToes) };

        for (var f = 0; f < frames; f++)
        {
            MotionFeatures.Compute(f, roots, yaws, left, right, hips, FrameRate, raw);
            foreach (var v in raw)
                _raw.Add(v);
            byte contact = 0;
            // On the heel or rolled onto the toes: either end low and still.
            if (Planted(left, f, lowest[0]) || Planted(leftToes, f, lowest[1]))
                contact |= 1;
            if (Planted(right, f, lowest[2]) || Planted(rightToes, f, lowest[3]))
                contact |= 2;
            _contacts.Add(contact);
        }

        var added = new MotionClip(clip.ResourceName + (mirror ? " (mirrored)" : ""), tag ?? clip.ResourceName, start, frames, mirror);
        _clips.Add(added);
        return added;
    }

    /// <summary>The database of every clip added, its features normalised over all of them.</summary>
    public MotionDatabase Build(string credit = "")
    {
        if (_contacts.Count == 0)
            throw new InvalidOperationException("No clips were added.");
        var raw = _raw.ToArray();
        var mean = new float[MotionFeatures.Count];
        var scale = new float[MotionFeatures.Count];
        MotionFeatures.Statistics(raw, Weights, mean, scale);
        for (var i = 0; i < raw.Length; i++)
        {
            var k = i % MotionFeatures.Count;
            raw[i] = (raw[i] - mean[k]) / scale[k];
        }

        var database = new MotionDatabase { Credit = credit };
        database.SetData(FrameRate, _clips, _poses.ToArray(), raw, _contacts.ToArray(), mean, scale, Weights);
        return database;
    }

    /// <summary>
    /// <paramref name="pose"/> mirrored left to right into <paramref name="into"/>: each bone takes its mirror bone's rotation
    /// reflected in the character's YZ plane, and the hips move and turn the other way.
    /// </summary>
    public static void Mirror(HumanoidPose pose, HumanoidPose into)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(into);
        foreach (var bone in HumanoidBones.All)
        {
            if (bone == HumanoidBone.Hips)
                continue;
            var mirror = HumanoidBones.Mirror(bone);
            into[mirror] = HumanoidRig.JointAnglesOf(mirror, Reflect(HumanoidRig.JointRotation(bone, pose[bone])));
        }

        var hips = pose.Hips;
        var (yaw, pitch, roll) = HumanoidRig.HipsAnglesOf(Reflect(HumanoidRig.HipsRotation(hips)));
        into.Hips = new HipsPose(hips.Offset with { X = -hips.Offset.X }, yaw, pitch, roll);
    }

    // A rotation reflected in the canonical YZ plane (X is left): the axis's X stays, the angle turns the other way.
    private static Quaternion Reflect(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);

    private static float Lowest(Vector3[] points)
    {
        var lowest = float.MaxValue;
        foreach (var p in points)
            lowest = MathF.Min(lowest, p.Y);
        return lowest;
    }

    // A centred moving average over ±radius frames (fewer at the ends).
    private static void Smooth(Vector2[] values, int radius)
    {
        var x = values.Select(v => v.X).ToArray();
        var y = values.Select(v => v.Y).ToArray();
        Smooth(x, radius);
        Smooth(y, radius);
        for (var f = 0; f < values.Length; f++)
            values[f] = new Vector2(x[f], y[f]);
    }

    private static void Smooth(float[] values, int radius)
    {
        if (radius <= 0 || values.Length < 3)
            return;
        var source = (float[])values.Clone();
        for (var f = 0; f < values.Length; f++)
        {
            int a = Math.Max(f - radius, 0), b = Math.Min(f + radius, values.Length - 1);
            var sum = 0f;
            for (var i = a; i <= b; i++)
                sum += source[i];
            values[f] = sum / (b - a + 1);
        }
    }

    private bool Planted(Vector3[] foot, int frame, float lowest)
    {
        var velocity = MotionFeatures.Velocity(foot, frame, FrameRate);
        return new Vector2(velocity.X, velocity.Z).Length() < ContactSpeed && foot[frame].Y - lowest < ContactHeight;
    }

    private void Store(HumanoidPose pose)
    {
        var hips = pose.Hips;
        _poses.Add(hips.Offset.X);
        _poses.Add(hips.Offset.Y);
        _poses.Add(hips.Offset.Z);
        _poses.Add(hips.Yaw);
        _poses.Add(hips.Pitch);
        _poses.Add(hips.Roll);
        for (var b = 0; b < MotionDatabase.BoneCount; b++)
        {
            var angles = pose[(HumanoidBone)(MotionDatabase.FirstBone + b)];
            _poses.Add(angles.Flex);
            _poses.Add(angles.Abduct);
            _poses.Add(angles.Twist);
        }
    }
}
