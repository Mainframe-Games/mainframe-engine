using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Records what a <see cref="ProceduralLocomotion3D"/> (or anything else) writes on a <see cref="HumanoidRig"/> into an
/// ordinary <see cref="Animation"/> (G1g.1): a rotation track per joint, and the hips' position and rotation with the rig's
/// world motion since the first capture folded in, like a G1c clip baked with root <see cref="PoseRootMode.Motion"/>. So
/// <see cref="AnimationChecks"/> measures generated motion with the same rules as baked clips, and <c>mfe anim gait</c>
/// writes clips a game can play. A skeleton rig records every bone (bone tracks on <c>path</c>); a rig of nodes records its
/// mapped joints (node tracks at <c>path/joint</c>). It allocates: it is for tests and tools, never on during play.
/// </summary>
public sealed class LocomotionRecorder
{
    private readonly HumanoidRig _rig;
    private readonly NodePath _path;
    private readonly int[] _joints;
    private readonly int _hips;
    private readonly List<float> _times = [];
    private readonly List<Quaternion>[] _rotations;
    private readonly List<Vector3> _hipsPositions = [];
    private Transform3D _startInverse;

    /// <param name="rig">The rig to record.</param>
    /// <param name="path">The tracks' target: the skeleton's path for a skeleton rig, the joints root's for a rig of nodes
    /// (each joint's track then targets <c>path/joint</c>).</param>
    public LocomotionRecorder(HumanoidRig rig, NodePath path)
    {
        ArgumentNullException.ThrowIfNull(rig);
        _rig = rig;
        _path = path;
        _hips = rig.GetRigBone(HumanoidBone.Hips);
        var joints = rig.Joints;
        _joints = joints is NodeJoints nodes
            ? [.. HumanoidBones.All.Select(rig.GetRigBone).Where(i => i >= 0 && i < nodes.NodeCount).Distinct().Order()]
            : [.. Enumerable.Range(0, joints.Count)];
        _rotations = [.. _joints.Select(_ => new List<Quaternion>())];
    }

    /// <summary>Samples captured so far.</summary>
    public int Count => _times.Count;

    /// <summary>Samples the rig's current pose at <paramref name="time"/> (seconds; the first capture is the clip's 0).</summary>
    public void Capture(float time)
    {
        var joints = _rig.Joints;
        var space = _rig.SpaceTransform;
        if (_times.Count == 0)
            _startInverse = space.AffineInverse();
        _times.Add(time);
        for (var j = 0; j < _joints.Length; j++)
            _rotations[j].Add(joints.GetPoseRotation(_joints[j]));
        if (_hips < 0)
            return;

        // The hips relative to where the rig stood at the first capture, in its parent's space.
        var parent = joints.GetParent(_hips);
        var parentGlobal = parent >= 0 ? joints.GetGlobalPose(parent) : Transform3D.Identity;
        var local = parentGlobal.AffineInverse() * (_startInverse * space) * joints.GetGlobalPose(_hips);
        local.Decompose(out var position, out var rotation, out _);
        _hipsPositions.Add(position);
        _rotations[Array.IndexOf(_joints, _hips)][^1] = Quaternion.Normalize(rotation);
    }

    /// <summary>The clip of every capture, starting at 0 s.</summary>
    public Animation ToAnimation(string name, AnimationLoopMode loop = AnimationLoopMode.None)
    {
        if (_times.Count == 0)
            throw new InvalidOperationException("Nothing was captured.");
        var start = _times[0];
        var times = _times.Select(t => t - start).ToArray();
        var animation = new Animation { ResourceName = name, Length = times[^1], LoopMode = loop };
        var joints = _rig.Joints;
        var nodes = joints is NodeJoints;
        for (var j = 0; j < _joints.Length; j++)
        {
            var (path, bone) = Target(joints.GetName(_joints[j]), nodes);
            var values = _rotations[j].ToArray();
            for (var k = 1; k < values.Length; k++)
                if (Quaternion.Dot(values[k - 1], values[k]) < 0f)
                    values[k] = -values[k]; // one hemisphere: no flips between samples
            animation.AddTrack(new Rotation3DTrack { Path = path, Bone = bone, Times = times, Values = values });
            if (_joints[j] == _hips)
                animation.AddTrack(new Position3DTrack { Path = path, Bone = bone, Times = times, Values = [.. _hipsPositions] });
        }

        return animation;
    }

    private (NodePath Path, string Bone) Target(string joint, bool nodes) =>
        nodes ? (new NodePath(_path.IsEmpty ? joint : $"{_path}/{joint}"), "") : (_path, joint);
}
