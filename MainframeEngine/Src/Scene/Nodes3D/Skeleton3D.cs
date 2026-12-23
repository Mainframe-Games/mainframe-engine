using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A 3D bone hierarchy (Godot 4's <c>Skeleton3D</c>, ADR 0207): bones are data, not nodes. Each bone has a name, a parent
/// (−1 for roots; parents come before their children) and a rest transform relative to its parent; at run time each has a
/// pose (position, rotation, scale relative to its parent) that an <see cref="AnimationPlayer"/> or code sets. Skinned
/// <see cref="MeshInstance3D"/>s whose <see cref="MeshInstance3D.Skeleton"/> names this node deform with the pose, and
/// <see cref="BoneAttachment3D"/> children follow a bone.
/// </summary>
/// <remarks>
/// <para>Global poses (bone → skeleton space) are recomputed once when read after a change, parents first. The bone
/// arrays are what a scene saves (the rest pose); poses are not saved and start at the rest.</para>
/// <para>A playing <see cref="AnimationPlayer"/> only asks for its pose. The first read has it worked out, together with those of the
/// tree's other skeletons on all cores (#366).</para>
/// <para>Setting a pose inside a tree queues one deferred update per frame, which moves the attachments and raises
/// <see cref="SkeletonUpdated"/>; it allocates nothing.</para>
/// </remarks>
[EditorIcon("bone", Family = EditorIconFamily.Space3D)]
public class Skeleton3D : Node3D
{
    private static readonly Action<object?> DeferredUpdate = static state => ((Skeleton3D)state!).FlushPose();

    private string[] _names = [];
    private int[] _parents = [];
    private Transform3D[] _rests = [];
    private readonly SkeletonPose _pose = new();
    private bool _bonesDirty = true;
    private bool _updateQueued;
    private SkeletonPoseQueue? _poseQueue; // something waits to be worked out: a player's pose, IK chains on it, or both
    private SkeletonPoser? _waitingPoser;
    private TwoBoneIk3D[] _waitingIk = [];
    private int _ikCount;
    private readonly List<BoneAttachment3D> _attachments = [];

    /// <summary>The bone names (unique; bone tracks and skins find bones by name).</summary>
    [Export]
    public string[] BoneNames
    {
        get => _names;
        set
        {
            FinishPose();
            _names = value ?? [];
            _bonesDirty = true;
        }
    }

    /// <summary>Each bone's parent index, −1 for a root. A parent comes before its children.</summary>
    [Export]
    public int[] BoneParents
    {
        get => _parents;
        set
        {
            FinishPose();
            _parents = value ?? [];
            _bonesDirty = true;
        }
    }

    /// <summary>Each bone's rest (bind) transform relative to its parent bone (or the skeleton for roots).</summary>
    [Export]
    public Transform3D[] BoneRests
    {
        get => _rests;
        set
        {
            FinishPose();
            _rests = value ?? [];
            _bonesDirty = true;
        }
    }

    /// <summary>Bumped whenever a pose or the bone set changes (skinned meshes and tools compare it).</summary>
    public int PoseVersion => _pose.Version;

    /// <summary>Bumped when the bones themselves change (names, parents, rests): skins re-match their bones.</summary>
    public int BonesVersion => _pose.BonesVersion;

    /// <summary>Raised after the pose changed, once per frame at the end of process (Godot's <c>skeleton_updated</c>).</summary>
    [Signal]
    public event Action? SkeletonUpdated;

    /// <summary>The number of bones.</summary>
    public int GetBoneCount()
    {
        EnsureBones();
        return _names.Length;
    }

    /// <summary>The bone named <paramref name="name"/>, or −1.</summary>
    public int FindBone(string name) => FindBone(name.AsSpan());

    /// <summary>The bone named <paramref name="name"/>, or −1 (no allocation).</summary>
    public int FindBone(ReadOnlySpan<char> name)
    {
        var names = _names;
        for (var i = 0; i < names.Length; i++)
            if (name.SequenceEqual(names[i]))
                return i;
        return -1;
    }

    public string GetBoneName(int bone) => _names[bone];

    public int GetBoneParent(int bone)
    {
        EnsureBones();
        return _parents[bone];
    }

    public Transform3D GetBoneRest(int bone)
    {
        EnsureBones();
        return _rests[bone];
    }

    /// <summary>
    /// Appends a bone (code-built skeletons; imports set the arrays). <paramref name="parent"/> must be an existing bone or
    /// −1. Returns the new bone's index.
    /// </summary>
    public int AddBone(string name, int parent, Transform3D rest)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        EnsureBones();
        if (parent < -1 || parent >= _names.Length)
            throw new ArgumentOutOfRangeException(nameof(parent), $"Bone parent {parent} does not exist.");
        BoneNames = [.. _names, name];
        BoneParents = [.. _parents, parent];
        BoneRests = [.. _rests, rest];
        EnsureBones();
        return _names.Length - 1;
    }

    public Vector3 GetBonePosePosition(int bone)
    {
        EnsureBones();
        return _pose.GetPosition(bone);
    }

    public Quaternion GetBonePoseRotation(int bone)
    {
        EnsureBones();
        return _pose.GetRotation(bone);
    }

    public Vector3 GetBonePoseScale(int bone)
    {
        EnsureBones();
        return _pose.GetScale(bone);
    }

    /// <summary>The bone's pose relative to its parent.</summary>
    public Transform3D GetBonePose(int bone)
    {
        EnsureBones();
        return Transform3D.FromTrs(_pose.GetPosition(bone), _pose.GetRotation(bone), _pose.GetScale(bone));
    }

    public void SetBonePosePosition(int bone, Vector3 position)
    {
        EnsureBones();
        _pose.Positions[bone] = position;
        PoseChanged();
    }

    public void SetBonePoseRotation(int bone, Quaternion rotation)
    {
        EnsureBones();
        _pose.Rotations[bone] = rotation;
        PoseChanged();
    }

    public void SetBonePoseScale(int bone, Vector3 scale)
    {
        EnsureBones();
        _pose.Scales[bone] = scale;
        PoseChanged();
    }

    /// <summary>Sets the bone's whole pose relative to its parent (decomposed into position, rotation and scale).</summary>
    public void SetBonePose(int bone, Transform3D pose)
    {
        EnsureBones();
        pose.Decompose(out _pose.Positions[bone], out _pose.Rotations[bone], out _pose.Scales[bone]);
        PoseChanged();
    }

    /// <summary>Puts every bone back at its rest (Godot's <c>reset_bone_poses</c>).</summary>
    public void ResetBonePoses()
    {
        EnsureBones();
        _pose.Reset();
        QueueUpdate();
    }

    /// <summary>The bone's posed transform in skeleton space (Godot's <c>get_bone_global_pose</c>).</summary>
    public Transform3D GetBoneGlobalPose(int bone) => Transform3D.FromMatrix4x4(GetBoneGlobalPoseMatrix(bone));

    /// <summary>The bone's rest transform in skeleton space (Godot's <c>get_bone_global_rest</c>).</summary>
    public Transform3D GetBoneGlobalRest(int bone)
    {
        EnsureBones();
        return _pose.GlobalRestOf(bone);
    }

    /// <summary>The bone's posed transform in skeleton space as a row-vector matrix.</summary>
    internal Matrix4x4 GetBoneGlobalPoseMatrix(int bone) => Pose.Globals[bone];

    /// <summary>The bones and how they stand, once everything that waits is worked out.</summary>
    internal SkeletonPose Pose
    {
        get
        {
            EnsureBones();
            return _pose;
        }
    }

    /// <summary>
    /// Moves the attachments and raises <see cref="SkeletonUpdated"/> now (Godot's <c>force_update_all_bone_transforms</c>);
    /// normally that happens once at the end of the frame's process.
    /// </summary>
    public void ForceUpdatePose() => FlushPose();

    internal void AddAttachment(BoneAttachment3D attachment)
    {
        if (!_attachments.Contains(attachment))
            _attachments.Add(attachment);
    }

    internal void RemoveAttachment(BoneAttachment3D attachment) => _attachments.Remove(attachment);

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        if (_updateQueued)
        {
            _updateQueued = false;
            PoseChanged(); // queued outside a tree: queue it on this one
        }
    }

    private void PoseChanged()
    {
        _pose.Changed();
        QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (_updateQueued)
            return;
        _updateQueued = true;
        Tree?.CallDeferred(DeferredUpdate, this);
    }

    // ── Poses asked for by animation players (#366) ─────────────────────────────

    /// <summary>The pose as it is, for those that work out what waits.</summary>
    internal SkeletonPose UnfinishedPose => _pose;

    /// <summary><paramref name="poser"/> writes the pose when it is read, or at the end of the frame's process; at once outside a tree.</summary>
    internal void PoseRequested(SkeletonPoser poser)
    {
        Wait();
        _waitingPoser = poser;
        PoseChanged();
        if (_poseQueue is null)
            RunWaiting();
    }

    /// <summary><see cref="BonesVersion"/> with bones assigned just now counted, without finishing a pose that waits.</summary>
    internal int UpToDateBonesVersion
    {
        get
        {
            if (_bonesDirty)
                EnsureBones();
            return BonesVersion;
        }
    }

    /// <summary>IK chains wait to be solved.</summary>
    internal bool IkWaits => _ikCount > 0;

    /// <summary><paramref name="ik"/> solves its chain on the pose as it is now, when the pose is read (#368); chains go in the order they ask.</summary>
    internal void IkRequested(TwoBoneIk3D ik)
    {
        Wait();
        if (_ikCount == _waitingIk.Length)
            Array.Resize(ref _waitingIk, Math.Max(4, _ikCount * 2));
        _waitingIk[_ikCount++] = ik;
        PoseChanged();
        if (_poseQueue is null)
            RunWaiting();
    }

    private void Wait()
    {
        if (_poseQueue is not null)
            return;
        EnsureBones();
        if (Tree is { } tree)
            (_poseQueue = SkeletonPoseQueue.Of(tree)).Add(this);
    }

    /// <summary>Works out what waits. On any thread, while no other uses the skeleton.</summary>
    internal void RunWaiting()
    {
        _waitingPoser?.Run();
        _waitingPoser = null;
        for (var i = 0; i < _ikCount; i++)
            _waitingIk[i].SolveBones(this);
        Array.Clear(_waitingIk, 0, _ikCount);
        _ikCount = 0;
        _poseQueue = null;
        _pose.SolveGlobals();
    }

    /// <summary>
    /// The matrices of <paramref name="chain"/>, bones from a root down, each the parent of the next; from <paramref name="first"/>
    /// on. For a solver on a worker: it checks nothing.
    /// </summary>
    internal void SolveChain(ReadOnlySpan<int> chain, int first)
    {
        for (var c = first; c < chain.Length; c++)
            _pose.SolveGlobal(chain[c]);
    }

    /// <summary>A bone's matrix as last solved, whether or not the pose changed since.</summary>
    internal ref readonly Matrix4x4 SolvedGlobal(int bone) => ref _pose.SolvedGlobal(bone);

    /// <summary>Has a requested pose worked out now, with all others of the tree.</summary>
    internal void FinishPose() => _poseQueue?.Run();

    // ── Whole poses written by a rig (#367) ─────────────────────────────────────

    /// <summary>The crowd's frame that last had a walker write this skeleton on a worker (one walker a frame may).</summary>
    internal ulong WalkerFrame { get; set; } = ulong.MaxValue;

    /// <summary>The pose arrays, up to date, for a writer that calls <see cref="PoseWritten"/> after it.</summary>
    internal (Vector3[] Positions, Quaternion[] Rotations) OpenPose()
    {
        EnsureBones();
        return (_pose.Positions, _pose.Rotations);
    }

    internal void PoseWritten() => PoseChanged();

    /// <summary>
    /// Does on the main thread what a write needs of the tree (a requested pose worked out, the end of frame update queued),
    /// so that the write itself can be on a worker.
    /// </summary>
    internal void ExpectWrite()
    {
        EnsureBones();
        PoseChanged();
    }

    private void FlushPose()
    {
        _updateQueued = false;
        _ = Pose.Globals;
        var attachments = _attachments;
        for (var i = 0; i < attachments.Count; i++)
            attachments[i].Follow(this);
        SkeletonUpdated?.Invoke();
    }

    // Sizes the pose arrays to the bones (after the bone arrays were assigned) and resets the poses to the rests.
    // Every read and write of the pose comes through here, so it also waits for a requested one.
    private void EnsureBones()
    {
        FinishPose();
        if (!_bonesDirty)
            return;
        _bonesDirty = false;
        var count = _names.Length;
        if (_parents.Length != count)
            Array.Resize(ref _parents, count);
        if (_rests.Length != count)
        {
            var old = _rests.Length;
            Array.Resize(ref _rests, count);
            for (var i = old; i < count; i++)
                _rests[i] = Transform3D.Identity;
        }

        for (var i = 0; i < count; i++)
        {
            if (_parents[i] >= i || _parents[i] < -1)
            {
                Log.Error($"[Skeleton3D] '{Name}': bone {i} ('{_names[i]}') has parent {_parents[i]}; parents must come before their children. It is a root now.");
                _parents[i] = -1;
            }
        }

        _pose.SetBones(_names, _parents, _rests);
        QueueUpdate();
    }
}
