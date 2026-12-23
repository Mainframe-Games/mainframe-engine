using System.Numerics;

namespace MainframeEngine;

/// <summary>What a <see cref="BoneChain"/> is to reach, in the space of the skeleton.</summary>
internal record struct IkRequest
{
    public Vector3 Goal;
    public Vector3? Pole;
    public Quaternion? Rotation;
    public float Weight;
}

/// <summary>
/// Three bones of a skeleton that reach for a goal by <see cref="TwoBoneIk"/>: what <see cref="TwoBoneIk3D"/> and <see cref="Ecs.BoneIk"/> share. It keeps the rotations it
/// was given, so that a pose nobody has written since the last solve is solved from those, and not from its own result.
/// </summary>
internal sealed class BoneChain
{
    private const int Joints = 3;
    private readonly int[] _bones = new int[Joints];
    private readonly int[] _inPath = new int[Joints];
    private readonly Quaternion[] _animated = new Quaternion[Joints];
    private readonly Quaternion[] _written = new Quaternion[Joints];
    private int[] _path = []; // the bones from the skeleton's root to the end
    private bool _hasWritten;

    /// <summary>How far the end was from the goal after the last solve.</summary>
    public float Distance { get; private set; }

    /// <summary>Takes the bones of a skeleton. False, with what is wrong, when they are no chain.</summary>
    public bool Find(SkeletonPose pose, string root, string middle, string end, out string? problem)
    {
        _hasWritten = false;
        _bones[0] = pose.FindBone(root);
        _bones[1] = pose.FindBone(middle);
        _bones[2] = pose.FindBone(end);
        problem = $"the skeleton has no bone '{root}', '{middle}' or '{end}'";
        if (_bones[0] < 0 || _bones[1] < 0 || _bones[2] < 0)
            return false;

        var length = 0;
        for (var bone = _bones[2]; bone >= 0; bone = pose.ParentOf(bone))
            length++;
        _path = new int[length];
        for (var bone = _bones[2]; bone >= 0; bone = pose.ParentOf(bone))
            _path[--length] = bone;
        for (var j = 0; j < Joints; j++)
            _inPath[j] = Array.IndexOf(_path, _bones[j]);
        problem = $"'{end}' is not below '{middle}' below '{root}'";
        if (_inPath[0] < 0 || _inPath[0] >= _inPath[1] || _inPath[1] >= _inPath[2])
            return false;
        problem = null;
        return true;
    }

    /// <summary>
    /// Turns the bones of <paramref name="pose"/> as it is, and leaves the matrices of other bones as they were. On any thread, while no other uses the pose. The caller
    /// says that the pose changed.
    /// </summary>
    public void Solve(SkeletonPose pose, in IkRequest request)
    {
        var rotations = pose.Rotations;
        for (var j = 0; j < Joints; j++)
        {
            ref var rotation = ref rotations[_bones[j]];
            if (_hasWritten && rotation == _written[j])
                rotation = _animated[j];
            else
                _animated[j] = rotation;
        }

        _hasWritten = false;
        if (request.Weight <= 0f)
            return;

        SolvePath(pose, 0);
        var root = At(pose, 0);
        var mid = At(pose, 1);
        var pole = request.Pole is { } towards ? towards - root : Vector3.Zero;
        var newMid = TwoBoneIk.SolveMid(root, mid, At(pose, 2), request.Goal, pole, out var reached);
        Turn(pose, 0, mid - root, newMid - root, request.Weight);
        mid = At(pose, 1);
        Turn(pose, 1, At(pose, 2) - mid, reached - mid, request.Weight);
        if (request.Rotation is { } goalRotation)
            SetRotation(pose, 2, Quaternion.Normalize(Quaternion.Slerp(RotationOf(pose, _bones[2]), goalRotation, request.Weight)));

        Distance = Vector3.Distance(At(pose, 2), request.Goal);
        for (var j = 0; j < Joints; j++)
            _written[j] = rotations[_bones[j]];
        _hasWritten = true;
    }

    /// <summary>The part <paramref name="weight"/> of the shortest turn from one direction to another; null when one has no length.</summary>
    public static Quaternion? Arc(Vector3 from, Vector3 to, float weight) =>
        from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f
            ? null
            : Quaternion.Slerp(Quaternion.Identity, TwoBoneIk.FromTo(from, to), weight);

    private void SolvePath(SkeletonPose pose, int first)
    {
        for (var c = first; c < _path.Length; c++)
            pose.SolveGlobal(_path[c]);
    }

    private Vector3 At(SkeletonPose pose, int j) => pose.SolvedGlobal(_bones[j]).Translation;

    private static Quaternion RotationOf(SkeletonPose pose, int bone) =>
        Quaternion.Normalize(Transform3D.FromMatrix4x4(pose.SolvedGlobal(bone)).Basis.GetRotation());

    private void Turn(SkeletonPose pose, int j, Vector3 from, Vector3 to, float weight)
    {
        if (Arc(from, to, weight) is { } turn)
            SetRotation(pose, j, Quaternion.Normalize(turn * RotationOf(pose, _bones[j])));
    }

    private void SetRotation(SkeletonPose pose, int j, Quaternion global)
    {
        var at = _inPath[j];
        var parent = at > 0 ? RotationOf(pose, _path[at - 1]) : Quaternion.Identity;
        pose.Rotations[_bones[j]] = Quaternion.Normalize(Quaternion.Conjugate(parent) * global);
        SolvePath(pose, at);
    }
}
