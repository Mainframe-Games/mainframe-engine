using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The joints a <see cref="HumanoidRig"/> reads and writes: a <see cref="Skeleton3D"/>'s bones, those of a <see cref="SkeletonPose"/>, or a hierarchy
/// of <see cref="Node3D"/>s (G1g, rigs of nodes). Transforms are in the rig's space: the skeleton's, or the joints root's.
/// Parents always come before their children's index is used by callers (callers sort by depth).
/// </summary>
internal abstract class RigJoints
{
    public abstract int Count { get; }

    /// <summary>Whether the rig writes unmapped joints (a skeleton's back to their rest; a node rig leaves them alone).</summary>
    public abstract bool WritesUnmapped { get; }

    /// <summary>The joint is where a leg without a foot ends: it takes no writes.</summary>
    public virtual bool IsEnd(int joint) => false;

    /// <summary>World metres per rig unit.</summary>
    public abstract float MetresPerUnit { get; }

    /// <summary>Where the rig's space is in the world.</summary>
    public abstract Transform3D Space { get; }

    /// <summary>The joints' pose as arrays, for a writer that calls <see cref="PoseWritten"/> after it; none for joints that are nodes.</summary>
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

/// <summary>
/// <see cref="Node3D"/> joints under a root: the mapped nodes and their ancestors up to the root (not the root itself),
/// parents first, plus virtual end joints (a leg with no ankle node) that hang at an offset under a joint and are never
/// written. Rest = the joints' local transforms when this is built.
/// </summary>
internal sealed class NodeJoints : RigJoints
{
    private readonly Node3D[] _nodes;
    private readonly int[] _parents;
    private readonly string[] _names;
    private readonly Transform3D[] _rest;
    private readonly Transform3D[] _globalRest;
    private readonly Transform3D[] _globalPose;

    /// <param name="root">The rig's space; its global scale gives <see cref="MetresPerUnit"/>.</param>
    /// <param name="joints">Node paths relative to <paramref name="root"/> (the map's names).</param>
    /// <param name="ends">Virtual joints: a name and the path of the joint they hang under, at an offset in its local space.</param>
    public NodeJoints(Node3D root, IEnumerable<string> joints, IReadOnlyList<(string Name, string Parent, Vector3 Offset)> ends)
    {
        Root = root;
        var nodes = new List<Node3D>();
        var names = new List<string>();
        foreach (var path in joints)
        {
            var node = root.GetNodeOrNull<Node3D>(path)
                       ?? throw new ArgumentException($"The joint '{path}' is not a Node3D under '{root.Name}'.", nameof(joints));
            // The node and its ancestors up to the root, each once.
            var chain = new List<Node3D>();
            for (Node? at = node; at is not null && at != root; at = at.Parent)
            {
                if (at is not Node3D joint)
                    throw new ArgumentException($"'{at.Name}' between '{path}' and the joints root is not a Node3D.", nameof(joints));
                chain.Add(joint);
            }

            if (chain.Count == 0 || chain[^1].Parent != root)
                throw new ArgumentException($"The joint '{path}' is not under '{root.Name}'.", nameof(joints));
            foreach (var joint in chain)
            {
                if (nodes.Contains(joint))
                    continue;
                nodes.Add(joint);
                names.Add(root.GetPathTo(joint).ToString());
            }
        }

        // Parents first: sort by depth under the root.
        var order = Enumerable.Range(0, nodes.Count).OrderBy(i => Depth(nodes[i], root)).ToArray();
        nodes = [.. order.Select(i => nodes[i])];
        names = [.. order.Select(i => names[i])];

        var count = nodes.Count + ends.Count;
        _nodes = [.. nodes];
        _names = new string[count];
        _parents = new int[count];
        _rest = new Transform3D[count];
        _globalRest = new Transform3D[count];
        _globalPose = new Transform3D[count];
        for (var i = 0; i < nodes.Count; i++)
        {
            _names[i] = names[i];
            _parents[i] = nodes[i].Parent is Node3D parent ? nodes.IndexOf(parent) : -1;
            _rest[i] = nodes[i].Transform;
        }

        for (var e = 0; e < ends.Count; e++)
        {
            var i = nodes.Count + e;
            var parent = Array.IndexOf(_names, ends[e].Parent, 0, nodes.Count);
            if (parent < 0)
                throw new ArgumentException($"The end joint '{ends[e].Name}' hangs under '{ends[e].Parent}', which is not a joint.", nameof(ends));
            _names[i] = ends[e].Name;
            _parents[i] = parent;
            _rest[i] = new Transform3D(Basis.Identity, ends[e].Offset);
        }

        for (var i = 0; i < count; i++)
            _globalRest[i] = _parents[i] >= 0 ? _globalRest[_parents[i]] * _rest[i] : _rest[i];
    }

    public Node3D Root { get; }

    /// <summary>Joints with an index at or past this are virtual ends.</summary>
    public int NodeCount => _nodes.Length;

    public override int Count => _names.Length;

    public override bool WritesUnmapped => false;

    public override bool IsEnd(int joint) => joint >= _nodes.Length;

    public override float MetresPerUnit
    {
        get
        {
            var scale = Root.GlobalTransform.Basis.X.Length();
            return scale > 1e-6f && float.IsFinite(scale) ? scale : 1f;
        }
    }

    /// <summary>The node of a joint, or null for a virtual end.</summary>
    public Node3D? GetNode(int joint) => joint < _nodes.Length ? _nodes[joint] : null;

    public override Transform3D Space => Root.GlobalTransform;

    public override int GetParent(int joint) => _parents[joint];

    public override string GetName(int joint) => _names[joint];

    public override int Find(string name) => Array.IndexOf(_names, name);

    public override Transform3D GetRest(int joint) => _rest[joint];

    public override Transform3D GetGlobalRest(int joint) => _globalRest[joint];

    public override Quaternion GetPoseRotation(int joint) => joint < _nodes.Length ? _nodes[joint].Rotation : Quaternion.Identity;

    public override Transform3D GetGlobalPose(int joint)
    {
        // Joints are parents first, so one pass up to this joint fills every parent it needs.
        for (var i = 0; i <= joint; i++)
        {
            var local = i < _nodes.Length ? _nodes[i].Transform : _rest[i];
            _globalPose[i] = _parents[i] >= 0 ? _globalPose[_parents[i]] * local : local;
        }

        return _globalPose[joint];
    }

    public override void SetPoseRotation(int joint, Quaternion rotation)
    {
        if (joint < _nodes.Length)
            _nodes[joint].Rotation = rotation;
    }

    public override Vector3 GetPosePosition(int joint) => joint < _nodes.Length ? _nodes[joint].Position : Vector3.Zero;

    public override void SetPosePosition(int joint, Vector3 position)
    {
        if (joint < _nodes.Length)
            _nodes[joint].Position = position;
    }

    public override void ResetPoses()
    {
        for (var i = 0; i < _nodes.Length; i++)
            _nodes[i].Transform = _rest[i];
    }

    public override (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] SavePoses()
    {
        var saved = new (Vector3, Quaternion, Vector3)[_nodes.Length];
        for (var i = 0; i < saved.Length; i++)
            saved[i] = (_nodes[i].Position, _nodes[i].Rotation, _nodes[i].Scale);
        return saved;
    }

    public override void RestorePoses((Vector3 Position, Quaternion Rotation, Vector3 Scale)[] saved)
    {
        for (var i = 0; i < saved.Length; i++)
        {
            _nodes[i].Position = saved[i].Position;
            _nodes[i].Rotation = saved[i].Rotation;
            _nodes[i].Scale = saved[i].Scale;
        }
    }

    private static int Depth(Node node, Node root)
    {
        var depth = 0;
        for (var at = node.Parent; at is not null && at != root; at = at.Parent)
            depth++;
        return depth;
    }
}
