using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The joints a <see cref="HumanoidRig"/> reads and writes: the bones of a <see cref="SkeletonPose"/>, as an entity has it. Transforms are in the space of the
/// skeleton, and who moves the entity says where that is. A parent comes before its children.
/// </summary>
/// <param name="pose">The pose.</param>
/// <param name="metresPerUnit">The scale of the entity.</param>
/// <param name="joints">For joints that are entities, how many are; the bones after them are ends of legs. −1 for a skeleton.</param>
internal sealed class RigJoints(SkeletonPose pose, float metresPerUnit, int joints = -1)
{
    private Transform3D _space = Transform3D.Identity;

    public SkeletonPose Pose { get; } = pose;

    public int Count => Pose.BoneCount;

    /// <summary>Whether the rig writes unmapped joints (a skeleton's back to their rest; separate joints are left alone).</summary>
    public bool WritesUnmapped => joints < 0;

    /// <summary>The joint is where a leg without a foot ends: it takes no writes.</summary>
    public bool IsEnd(int joint) => joints >= 0 && joint >= joints;

    /// <summary>World metres per rig unit.</summary>
    public float MetresPerUnit => metresPerUnit;

    /// <summary>Where the rig's space is in the world.</summary>
    public Transform3D Space => _space;

    public void Place(in Transform3D space) => _space = space;

    /// <summary>The joints' pose as arrays, for a writer that calls <see cref="PoseWritten"/> after it.</summary>
    public (Vector3[] Positions, Quaternion[] Rotations) OpenPose() => (Pose.Positions, Pose.Rotations);

    /// <summary>The arrays of <see cref="OpenPose"/> were written.</summary>
    public void PoseWritten() => Pose.Changed();

    /// <summary>
    /// Whether a worker may write the joints in this frame of walkers: no other walker of it writes them (two with their own parts can share a skeleton).
    /// </summary>
    public bool Claim(ulong frame)
    {
        if (Pose.WalkedFrame == frame)
            return false;
        Pose.WalkedFrame = frame;
        return true;
    }

    /// <summary>On a worker, after the write of who has claimed them.</summary>
    public void SolveClaimed()
    {
        if (!Pose.HasIk)
            Pose.SolveGlobals();
    }

    public int GetParent(int joint) => Pose.ParentOf(joint);

    public string GetName(int joint) => Pose.NameOf(joint);

    public int Find(string name) => Pose.FindBone(name);

    public Transform3D GetRest(int joint) => Pose.RestOf(joint);

    public Transform3D GetGlobalRest(int joint) => Pose.GlobalRestOf(joint);

    public Quaternion GetPoseRotation(int joint) => Pose.GetRotation(joint);

    public Transform3D GetGlobalPose(int joint) => Pose.GlobalOf(joint);

    /// <summary>A joint's current local position.</summary>
    public Vector3 GetPosePosition(int joint) => Pose.GetPosition(joint);

    public void SetPoseRotation(int joint, Quaternion rotation) => Pose.SetRotation(joint, rotation);

    public void SetPosePosition(int joint, Vector3 position) => Pose.SetPosition(joint, position);

    /// <summary>Puts every joint back at its rest (keeping nothing).</summary>
    public void ResetPoses() => Pose.Reset();

    public (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] SavePoses()
    {
        var saved = new (Vector3, Quaternion, Vector3)[Count];
        for (var i = 0; i < saved.Length; i++)
            saved[i] = (Pose.GetPosition(i), Pose.GetRotation(i), Pose.GetScale(i));
        return saved;
    }

    public void RestorePoses((Vector3 Position, Quaternion Rotation, Vector3 Scale)[] saved)
    {
        for (var i = 0; i < saved.Length; i++)
        {
            Pose.SetPosition(i, saved[i].Position);
            Pose.SetRotation(i, saved[i].Rotation);
            Pose.SetScale(i, saved[i].Scale);
        }
    }
}
