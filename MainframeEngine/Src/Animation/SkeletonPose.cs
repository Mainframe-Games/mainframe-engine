using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The bones of one skeleton and how they stand now: each has a position, rotation and scale relative to its parent bone. A <see cref="Skeleton3D"/>
/// has one, and so has every entity with a <see cref="Ecs.Skeleton"/> (<see cref="Ecs.Skeletons.PoseOf"/>). Setting a pose allocates nothing.
/// </summary>
/// <remarks>Different poses may be used on different threads; one pose by one thread at a time.</remarks>
public sealed class SkeletonPose
{
    private string[] _names = [];
    private int[] _parents = [];
    private Transform3D[] _rests = [];
    private Vector3[] _positions = [];
    private Quaternion[] _rotations = [];
    private Vector3[] _scales = [];
    private Matrix4x4[] _globals = [];
    private bool _globalsDirty;

    internal SkeletonPose()
    {
    }

    /// <summary>The number of bones.</summary>
    public int BoneCount => _names.Length;

    /// <summary>Bumped whenever a bone moves or the bones change.</summary>
    public int Version { get; private set; }

    /// <summary>Bumped when there are other bones: indices from <see cref="FindBone"/> are looked up again then.</summary>
    public int BonesVersion { get; private set; }

    /// <summary>The bone named <paramref name="name"/>, or −1.</summary>
    /// <param name="name">Its name.</param>
    public int FindBone(ReadOnlySpan<char> name)
    {
        for (var i = 0; i < _names.Length; i++)
            if (name.SequenceEqual(_names[i]))
                return i;
        return -1;
    }

    /// <summary>The name of a bone.</summary>
    /// <param name="bone">Its index.</param>
    public string NameOf(int bone) => _names[bone];

    /// <summary>The parent of a bone, −1 for a root. A parent comes before its children.</summary>
    /// <param name="bone">Its index.</param>
    public int ParentOf(int bone) => _parents[bone];

    /// <summary>A bone's rest relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    public Transform3D RestOf(int bone) => _rests[bone];

    /// <summary>A bone's rest in the space of the skeleton.</summary>
    /// <param name="bone">Its index.</param>
    public Transform3D GlobalRestOf(int bone)
    {
        var global = _rests[bone];
        for (var parent = _parents[bone]; parent >= 0; parent = _parents[parent])
            global = _rests[parent] * global;
        return global;
    }

    /// <summary>Where a bone is, relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    public Vector3 GetPosition(int bone) => _positions[bone];

    /// <summary>How a bone is turned, relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    public Quaternion GetRotation(int bone) => _rotations[bone];

    /// <summary>A bone's scale, relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    public Vector3 GetScale(int bone) => _scales[bone];

    /// <summary>Moves a bone relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    /// <param name="position">Where to.</param>
    public void SetPosition(int bone, Vector3 position)
    {
        _positions[bone] = position;
        Changed();
    }

    /// <summary>Turns a bone relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    /// <param name="rotation">How.</param>
    public void SetRotation(int bone, Quaternion rotation)
    {
        _rotations[bone] = rotation;
        Changed();
    }

    /// <summary>Scales a bone relative to its parent.</summary>
    /// <param name="bone">Its index.</param>
    /// <param name="scale">How much.</param>
    public void SetScale(int bone, Vector3 scale)
    {
        _scales[bone] = scale;
        Changed();
    }

    /// <summary>A bone's transform in the space of the skeleton.</summary>
    /// <param name="bone">Its index.</param>
    public Transform3D GlobalOf(int bone) => Transform3D.FromMatrix4x4(Globals[bone]);

    /// <summary>Puts every bone back at its rest.</summary>
    public void Reset()
    {
        for (var i = 0; i < _names.Length; i++)
            _rests[i].Decompose(out _positions[i], out _rotations[i], out _scales[i]);
        Changed();
    }

    /// <summary>The step of <see cref="Ecs.Animators"/> that last moved it: one animator may.</summary>
    internal uint AnimatedStep { get; set; }

    /// <summary>The frame of walkers one of whom writes it on a worker.</summary>
    internal ulong WalkedFrame { get; set; } = ulong.MaxValue;

    /// <summary>In the last frame a <see cref="Ecs.BoneIk"/> changed it after everybody else.</summary>
    internal bool HasIk { get; set; }

    /// <summary>Every bone's row-vector matrix in the space of the skeleton, until the pose changes.</summary>
    internal ReadOnlySpan<Matrix4x4> Globals
    {
        get
        {
            if (_globalsDirty)
                SolveGlobals();
            return _globals;
        }
    }

    /// <summary>The pose itself, for a writer that calls <see cref="Changed"/>.</summary>
    internal Vector3[] Positions => _positions;

    /// <inheritdoc cref="Positions"/>
    internal Quaternion[] Rotations => _rotations;

    /// <inheritdoc cref="Positions"/>
    internal Vector3[] Scales => _scales;

    /// <summary>Takes other bones, which start at their rests. The arrays are the caller's, as long as each other, parents first.</summary>
    internal void SetBones(string[] names, int[] parents, Transform3D[] rests)
    {
        (_names, _parents, _rests) = (names, parents, rests);
        if (_positions.Length != names.Length)
        {
            _positions = new Vector3[names.Length];
            _rotations = new Quaternion[names.Length];
            _scales = new Vector3[names.Length];
            _globals = new Matrix4x4[names.Length];
        }

        BonesVersion++;
        Reset();
    }

    /// <summary>The pose was written.</summary>
    internal void Changed()
    {
        _globalsDirty = true;
        Version++;
    }

    /// <summary>Whether the pose was written since its bones' matrices were worked out.</summary>
    internal bool IsUnsolved => _globalsDirty;

    /// <summary>Works out the bones' matrices from the pose.</summary>
    internal void SolveGlobals()
    {
        _globalsDirty = false;
        for (var i = 0; i < _names.Length; i++)
            SolveGlobal(i);
    }

    /// <summary>The matrix of one bone, whose parent's is right. For a solver that goes down a chain: it checks nothing.</summary>
    internal void SolveGlobal(int bone)
    {
        var local = Matrix4x4.CreateScale(_scales[bone]) * Matrix4x4.CreateFromQuaternion(_rotations[bone]);
        local.Translation = _positions[bone];
        var parent = _parents[bone];
        _globals[bone] = parent >= 0 ? local * _globals[parent] : local;
    }

    /// <summary>A bone's matrix as last solved, whether or not the pose changed since.</summary>
    internal ref readonly Matrix4x4 SolvedGlobal(int bone) => ref _globals[bone];
}
