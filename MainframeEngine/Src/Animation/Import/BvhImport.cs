using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A <see cref="BvhFile"/> as the engine's own: a <see cref="Skeleton3D"/> of its joints (offsets as rest positions, in
/// metres), an <see cref="Animation"/> of its frames (a rotation track per joint, the root's position track: root motion),
/// and a <see cref="HumanoidMap"/> (G1g.4d). <see cref="HumanoidRig"/> then reads canonical poses off the skeleton, so a
/// clip from any BVH skeleton plays on any humanoid rig and builds a <see cref="MotionDatabase"/>. The 100STYLE dataset's
/// XSens skeleton has its own map (<see cref="XsensMap"/>): its <c>RightShoulder</c> is the upper arm and its
/// <c>RightHip</c> the thigh, which name detection would read otherwise. For tools and tests; allocates.
/// </summary>
public static class BvhImport
{
    /// <summary>The credit a database built from 100STYLE carries (CC BY 4.0 asks for it).</summary>
    public const string Credit100Style = "The 100STYLE Dataset - Ian Mason (CC BY 4.0, https://creativecommons.org/licenses/by/4.0/)";

    /// <summary>
    /// The XSens MVN skeleton 100STYLE records on, canonical bone to joint name. <c>Chest2</c> has no canonical bone: its
    /// rotation folds into <c>Chest3</c>'s.
    /// </summary>
    public static IReadOnlyDictionary<string, string> XsensMap { get; } = new Dictionary<string, string>
    {
        ["Hips"] = "Hips",
        ["Spine"] = "Chest",
        ["Chest"] = "Chest3",
        ["UpperChest"] = "Chest4",
        ["Neck"] = "Neck",
        ["Head"] = "Head",
        ["LeftShoulder"] = "LeftCollar",
        ["LeftUpperArm"] = "LeftShoulder",
        ["LeftLowerArm"] = "LeftElbow",
        ["LeftHand"] = "LeftWrist",
        ["RightShoulder"] = "RightCollar",
        ["RightUpperArm"] = "RightShoulder",
        ["RightLowerArm"] = "RightElbow",
        ["RightHand"] = "RightWrist",
        ["LeftUpperLeg"] = "LeftHip",
        ["LeftLowerLeg"] = "LeftKnee",
        ["LeftFoot"] = "LeftAnkle",
        ["LeftToes"] = "LeftToe",
        ["RightUpperLeg"] = "RightHip",
        ["RightLowerLeg"] = "RightKnee",
        ["RightFoot"] = "RightAnkle",
        ["RightToes"] = "RightToe",
    };

    /// <summary>The file is on 100STYLE's XSens skeleton (every joint <see cref="XsensMap"/> names is there).</summary>
    public static bool IsXsens(BvhFile bvh)
    {
        ArgumentNullException.ThrowIfNull(bvh);
        foreach (var name in XsensMap.Values)
            if (bvh.IndexOf(name) < 0)
                return false;
        return true;
    }

    /// <summary>A skeleton of the file's joints at rest (no rotation, each at its offset), <paramref name="scale"/> metres per unit.</summary>
    public static Skeleton3D ToSkeleton(BvhFile bvh, float scale, string name = "Skeleton")
    {
        ArgumentNullException.ThrowIfNull(bvh);
        var skeleton = new Skeleton3D { Name = name };
        foreach (var joint in bvh.Joints)
            skeleton.AddBone(joint.Name, joint.Parent, Transform3D.FromTrs(joint.Offset * scale, Quaternion.Identity, Vector3.One));
        return skeleton;
    }

    /// <summary>The bones of <see cref="ToSkeleton"/> without a node.</summary>
    public static Rig ToRig(BvhFile bvh, float scale, string name = "Skeleton")
    {
        ArgumentNullException.ThrowIfNull(bvh);
        return new Rig
        {
            ResourceName = name,
            BoneNames = [.. bvh.Joints.Select(static joint => joint.Name)],
            BoneParents = [.. bvh.Joints.Select(static joint => joint.Parent)],
            BoneRests = [.. bvh.Joints.Select(joint => Transform3D.FromTrs(joint.Offset * scale, Quaternion.Identity, Vector3.One))],
        };
    }

    /// <summary>
    /// The frames <c>[first, first + count)</c> (all by default) as a clip for <see cref="ToSkeleton"/>'s skeleton at
    /// <paramref name="path"/>: a rotation track per joint, a position track per joint with position channels (the root's:
    /// root motion), starting at 0 s.
    /// </summary>
    public static Animation ToAnimation(BvhFile bvh, float scale, NodePath path, string name, int first = 0, int count = -1)
    {
        ArgumentNullException.ThrowIfNull(bvh);
        if (count < 0)
            count = bvh.FrameCount - first;
        if (first < 0 || count < 2 || first + count > bvh.FrameCount)
            throw new ArgumentOutOfRangeException(nameof(count), $"Frames {first}..{first + count} of {bvh.FrameCount} (at least two).");
        var times = new float[count];
        for (var f = 0; f < count; f++)
            times[f] = f * bvh.FrameTime;
        var clip = new Animation { ResourceName = name, Length = times[^1] };
        for (var j = 0; j < bvh.Joints.Count; j++)
        {
            var joint = bvh.Joints[j];
            var rotations = new Quaternion[count];
            for (var f = 0; f < count; f++)
            {
                rotations[f] = bvh.LocalRotation(first + f, j);
                if (f > 0 && Quaternion.Dot(rotations[f - 1], rotations[f]) < 0f)
                    rotations[f] = -rotations[f]; // one hemisphere: no flips between samples
            }

            clip.AddTrack(new Rotation3DTrack { Path = path, Bone = joint.Name, Times = times, Values = rotations });
            if (!Array.Exists(joint.Channels, c => c <= BvhChannel.ZPosition))
                continue;
            var positions = new Vector3[count];
            for (var f = 0; f < count; f++)
                positions[f] = bvh.LocalPosition(first + f, j) * scale;
            clip.AddTrack(new Position3DTrack { Path = path, Bone = joint.Name, Times = times, Values = positions });
        }

        return clip;
    }

    /// <summary>
    /// The frames <c>[first, first + count)</c> retargeted onto <paramref name="target"/> (whose skeleton is at
    /// <paramref name="targetPath"/>), at the file's frame rate: each frame read as a canonical pose off the file's own
    /// skeleton and written on the target, with the root's path scaled by the ratio of hip heights (both grounds at y = 0).
    /// Joint angles carry over as they are, so rest-pose differences (a T-pose file on an A-pose model) cancel; each is clamped to its <see cref="HumanoidLimits"/> range (mocap's
    /// toes and elbows overshoot), and the feet are set on the target's ground. The result
    /// is an ordinary clip of the target: <see cref="AnimationChecks"/> and <see cref="MotionDatabaseBuilder"/> take it.
    /// </summary>
    public static Animation Retarget(BvhFile bvh, HumanoidRig target, NodePath targetPath, string name, int first = 0, int count = -1)
    {
        ArgumentNullException.ThrowIfNull(bvh);
        ArgumentNullException.ThrowIfNull(target);
        if (count < 0)
            count = bvh.FrameCount - first;
        if (first < 0 || count < 2 || first + count > bvh.FrameCount)
            throw new ArgumentOutOfRangeException(nameof(count), $"Frames {first}..{first + count} of {bvh.FrameCount} (at least two).");
        var scale = bvh.GuessScale();
        var skeleton = ToRig(bvh, scale).CreatePose();
        var source = new HumanoidRig(skeleton, Map(bvh, skeleton, out _));
        var sourceRest = source.RestCanonicalPosition(HumanoidBone.Hips);
        var targetRest = target.RestCanonicalPosition(HumanoidBone.Hips);
        var ratio = target.Proportions.HipHeight / source.Proportions.HipHeight;
        var poses = new HumanoidPose[count];
        var lows = new float[count];
        for (var f = 0; f < count; f++)
        {
            for (var j = 0; j < bvh.Joints.Count; j++)
            {
                skeleton.SetRotation(j, bvh.LocalRotation(first + f, j));
                skeleton.SetPosition(j, bvh.LocalPosition(first + f, j) * scale);
            }

            var pose = poses[f] = source.ReadPose();
            pose.Hips = pose.Hips with { Offset = (sourceRest + pose.Hips.Offset) * ratio - targetRest };
            for (var b = 1; b < HumanoidBones.Count; b++)
            {
                var bone = (HumanoidBone)b;
                var a = pose[bone];
                pose[bone] = new JointAngles(HumanoidLimits.Get(bone, JointComponent.Flex).Clamp(a.Flex),
                    HumanoidLimits.Get(bone, JointComponent.Abduct).Clamp(a.Abduct), HumanoidLimits.Get(bone, JointComponent.Twist).Clamp(a.Twist));
            }

            target.ApplyPose(pose);
            lows[f] = LowestFoot(target);
        }

        // The feet on the ground: the 5th percentile of each frame's lowest foot point at the target's rest height (a run's
        // flight lifts the median; the source's ground and toe lengths differ from the target's).
        target.ApplyPose(target.RestPose());
        Array.Sort(lows);
        var lift = LowestFoot(target) - lows[count / 20];
        var recorder = new LocomotionRecorder(target, targetPath);
        for (var f = 0; f < count; f++)
        {
            var pose = poses[f];
            pose.Hips = pose.Hips with { Offset = pose.Hips.Offset + new Vector3(0f, lift, 0f) };
            target.ApplyPose(pose);
            recorder.Capture(f * bvh.FrameTime);
        }

        return recorder.ToAnimation(name);
    }

    // The lowest of the feet and toes above the target's origin (canonical metres).
    private static float LowestFoot(HumanoidRig rig)
    {
        var low = float.MaxValue;
        foreach (var bone in (ReadOnlySpan<HumanoidBone>)[HumanoidBone.LeftFoot, HumanoidBone.RightFoot, HumanoidBone.LeftToes, HumanoidBone.RightToes])
        {
            var joint = rig.GetRigBone(bone);
            if (joint >= 0)
                low = MathF.Min(low, rig.ToCharacterSpace(rig.GetJointGlobalPose(joint).Origin).Y);
        }

        return low;
    }

    /// <summary>The humanoid map of the bones of <see cref="ToRig"/>: <see cref="XsensMap"/> for 100STYLE, else detected from the names.</summary>
    public static HumanoidMap Map(BvhFile bvh, SkeletonPose skeleton, out HumanoidMapReport report) =>
        HumanoidMap.Detect(skeleton, IsXsens(bvh) ? XsensMap : null, out report);

    /// <summary>The humanoid map of <see cref="ToSkeleton"/>'s skeleton: <see cref="XsensMap"/> for 100STYLE, else detected from the names.</summary>
    public static HumanoidMap Map(BvhFile bvh, Skeleton3D skeleton, out HumanoidMapReport report) =>
        HumanoidMap.Detect(skeleton, IsXsens(bvh) ? XsensMap : null, out report);
}
