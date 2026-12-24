using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The joints a <see cref="HumanoidRig"/> reads and writes: a <see cref="Skeleton3D"/>'s bones, or those of a <see cref="SkeletonPose"/>.
/// Transforms are in the rig's space: the skeleton's.
/// Parents always come before their children's index is used by callers (callers sort by depth).
/// </summary>
internal abstract class RigJoints
{
    public abstract int Count { get; }

    /// <summary>Whether the rig writes unmapped joints (a skeleton's back to their rest; separate joints are left alone).</summary>
    public abstract bool WritesUnmapped { get; }

    /// <summary>The joint is where a leg without a foot ends: it takes no writes.</summary>
    public virtual bool IsEnd(int joint) => false;

    /// <summary>World metres per rig unit.</summary>
    public abstract float MetresPerUnit { get; }

    /// <summary>Where the rig's space is in the world.</summary>
    public abstract Transform3D Space { get; }

    /// <summary>The joints' pose as arrays, for a writer that calls <see cref="PoseWritten"/> after it.</summary>
    public virtual (Vector3[]? Positions, Quaternion[]? Rotations) OpenPose() => default;

    /// <summary>The arrays of <see cref="OpenPose"/> were written.</summary>
    public virtual void PoseWritten()
    {
    }

    /// <summary>
    /// Whether a worker may write the joints in this frame of walkers: they are arrays that no other walker of it writes (two with their own
    /// parts can share a skeleton).
    /// </summary>
    public virtual bool Claim(ulong frame) => false;

    /// <summary>On a worker, after the write of who has claimed them.</summary>
    public virtual void SolveClaimed()
    {
    }

    public abstract int GetParent(int joint);

    public abstract string GetName(int joint);

    public abstract int Find(string name);

    public abstract Transform3D GetRest(int joint);

    public abstract Transform3D GetGlobalRest(int joint);

    public abstract Quaternion GetPoseRotation(int joint);

    public abstract Transform3D GetGlobalPose(int joint);

    /// <summary>A joint's current local position.</summary>
    public abstract Vector3 GetPosePosition(int joint);

    public abstract void SetPoseRotation(int joint, Quaternion rotation);

    public abstract void SetPosePosition(int joint, Vector3 position);

    /// <summary>Puts every joint back at its rest (keeping nothing).</summary>
    public abstract void ResetPoses();

    public abstract (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] SavePoses();

    public abstract void RestorePoses((Vector3 Position, Quaternion Rotation, Vector3 Scale)[] saved);
}

/// <summary>A <see cref="Skeleton3D"/>'s bones.</summary>
internal sealed class SkeletonJoints(Skeleton3D skeleton) : RigJoints
{
    public Skeleton3D Skeleton { get; } = skeleton;

    public override int Count => Skeleton.GetBoneCount();

    public override bool WritesUnmapped => true;

    public override float MetresPerUnit
    {
        get
        {
            var scale = Skeleton.GlobalTransform.Basis.X.Length();
            return scale > 1e-6f && float.IsFinite(scale) ? scale : 1f;
        }
    }

    public override Transform3D Space => Skeleton.GlobalTransform;

    public override (Vector3[]? Positions, Quaternion[]? Rotations) OpenPose() => Skeleton.OpenPose();

    public override void PoseWritten() => Skeleton.PoseWritten();

    public override bool Claim(ulong frame)
    {
        if (Skeleton.WalkerFrame == frame)
            return false;
        Skeleton.WalkerFrame = frame;
        Skeleton.ExpectWrite();
        return true;
    }

    public override void SolveClaimed() => Skeleton.UnfinishedPose.SolveGlobals();

    public override int GetParent(int joint) => Skeleton.GetBoneParent(joint);

    public override string GetName(int joint) => Skeleton.GetBoneName(joint);

    public override int Find(string name) => Skeleton.FindBone(name);

    public override Transform3D GetRest(int joint) => Skeleton.GetBoneRest(joint);

    public override Transform3D GetGlobalRest(int joint) => Skeleton.GetBoneGlobalRest(joint);

    public override Quaternion GetPoseRotation(int joint) => Skeleton.GetBonePoseRotation(joint);

    public override Transform3D GetGlobalPose(int joint) => Skeleton.GetBoneGlobalPose(joint);

    public override Vector3 GetPosePosition(int joint) => Skeleton.GetBonePosePosition(joint);

    public override void SetPoseRotation(int joint, Quaternion rotation) => Skeleton.SetBonePoseRotation(joint, rotation);

    public override void SetPosePosition(int joint, Vector3 position) => Skeleton.SetBonePosePosition(joint, position);

    public override void ResetPoses() => Skeleton.ResetBonePoses();

    public override (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] SavePoses()
    {
        var saved = new (Vector3, Quaternion, Vector3)[Count];
        for (var i = 0; i < saved.Length; i++)
            saved[i] = (Skeleton.GetBonePosePosition(i), Skeleton.GetBonePoseRotation(i), Skeleton.GetBonePoseScale(i));
        return saved;
    }

    public override void RestorePoses((Vector3 Position, Quaternion Rotation, Vector3 Scale)[] saved)
    {
        for (var i = 0; i < saved.Length; i++)
        {
            Skeleton.SetBonePosePosition(i, saved[i].Position);
            Skeleton.SetBonePoseRotation(i, saved[i].Rotation);
            Skeleton.SetBonePoseScale(i, saved[i].Scale);
        }
    }
}

/// <summary>The bones of a <see cref="SkeletonPose"/>, as an entity has it. Who moves the entity says where it is.</summary>
/// <param name="pose">The pose.</param>
/// <param name="metresPerUnit">The scale of the entity.</param>
/// <param name="joints">For joints that are entities, how many are; the bones after them are ends of legs. −1 for a skeleton.</param>
internal sealed class PoseJoints(SkeletonPose pose, float metresPerUnit, int joints = -1) : RigJoints
{
    private Transform3D _space = Transform3D.Identity;

    public SkeletonPose Pose { get; } = pose;

    public override int Count => Pose.BoneCount;

    public override bool WritesUnmapped => joints < 0;

    public override bool IsEnd(int joint) => joints >= 0 && joint >= joints;

    public override float MetresPerUnit => metresPerUnit;

    public override Transform3D Space => _space;

    public void Place(in Transform3D space) => _space = space;

    public override (Vector3[]? Positions, Quaternion[]? Rotations) OpenPose() => (Pose.Positions, Pose.Rotations);

    public override void PoseWritten() => Pose.Changed();

    public override bool Claim(ulong frame)
    {
        if (Pose.WalkedFrame == frame)
            return false;
        Pose.WalkedFrame = frame;
        return true;
    }

    public override void SolveClaimed()
    {
        if (!Pose.HasIk)
            Pose.SolveGlobals();
    }

    public override int GetParent(int joint) => Pose.ParentOf(joint);

    public override string GetName(int joint) => Pose.NameOf(joint);

    public override int Find(string name) => Pose.FindBone(name);

    public override Transform3D GetRest(int joint) => Pose.RestOf(joint);

    public override Transform3D GetGlobalRest(int joint) => Pose.GlobalRestOf(joint);

    public override Quaternion GetPoseRotation(int joint) => Pose.GetRotation(joint);

    public override Transform3D GetGlobalPose(int joint) => Pose.GlobalOf(joint);

    public override Vector3 GetPosePosition(int joint) => Pose.GetPosition(joint);

    public override void SetPoseRotation(int joint, Quaternion rotation) => Pose.SetRotation(joint, rotation);

    public override void SetPosePosition(int joint, Vector3 position) => Pose.SetPosition(joint, position);

    public override void ResetPoses() => Pose.Reset();

    public override (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] SavePoses()
    {
        var saved = new (Vector3, Quaternion, Vector3)[Count];
        for (var i = 0; i < saved.Length; i++)
            saved[i] = (Pose.GetPosition(i), Pose.GetRotation(i), Pose.GetScale(i));
        return saved;
    }

    public override void RestorePoses((Vector3 Position, Quaternion Rotation, Vector3 Scale)[] saved)
    {
        for (var i = 0; i < saved.Length; i++)
        {
            Pose.SetPosition(i, saved[i].Position);
            Pose.SetRotation(i, saved[i].Rotation);
            Pose.SetScale(i, saved[i].Scale);
        }
    }
}
