using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Runtime two-bone IK (ADR 0311, Godot's <c>TwoBoneIK3D</c>): each frame, after the animation, turns a chain's root and
/// middle joint (hip and knee, shoulder and elbow) so its end (the ankle, the wrist) reaches <see cref="Target"/>, the
/// middle joint bending towards <see cref="Pole"/>. The chain is three <see cref="Node3D"/>s (<see cref="Root"/>,
/// <see cref="Middle"/>, <see cref="End"/>, each below the one before, other nodes allowed between) or, when the node is a
/// child of a <see cref="Skeleton3D"/>, three bones (<see cref="RootBone"/>, <see cref="MiddleBone"/>, <see cref="EndBone"/>).
/// Plants a foot while kneeling or on stairs, or reaches a hand for a rail.
/// </summary>
/// <remarks>
/// Joints turn by the shortest arc, so their own twist is kept; a target out of reach straightens the chain towards it.
/// <see cref="Influence"/> blends from the animated pose (0) to the solved one (1). A joint the animation did not re-pose
/// since the last solve (no track, a paused player) is solved from its stored animated rotation, so the IK never feeds
/// on itself. It runs at a high <see cref="Node.ProcessPriority"/> (after <see cref="AnimationPlayer"/>, before a
/// <see cref="PhysicalBoneSimulator3D"/>); in the editor only inside a running Simulate. <see cref="Solve"/> runs it now.
/// On a skeleton it only notes the target: the first read of the pose has the chain solved, together with those of the tree's
/// other skeletons on all cores (#368).
/// </remarks>
[EditorIcon("bone", Family = EditorIconFamily.Space3D)]
public sealed class TwoBoneIk3D : Node3D
{
    private const int Joints = 3;
    private readonly Node3D?[] _nodes = new Node3D?[Joints];
    private readonly Quaternion[] _animated = new Quaternion[Joints];
    private readonly Quaternion[] _written = new Quaternion[Joints];
    private bool _hasWritten;
    private Skeleton3D? _skeleton;
    private Node3D? _target, _pole;
    private bool _resolved;

    // On a skeleton: the chain in it, and what a solve that waits needs.
    private readonly BoneChain _chain = new();
    private int _bonesVersion;
    private bool _waits;
    private IkRequest _request;
    private float _distance;

    public TwoBoneIk3D()
    {
        ProcessPriority = 900; // after the AnimationPlayer, before the physical bone simulator (1000)
    }

    /// <summary>The node the chain's end reaches for (its global position).</summary>
    [Export]
    public NodePath Target
    {
        get;
        set
        {
            field = value;
            _resolved = false;
        }
    } = new();

    /// <summary>The node the middle joint bends towards (empty: the bend of the animated pose is kept).</summary>
    [Export]
    public NodePath Pole
    {
        get;
        set
        {
            field = value;
            _resolved = false;
        }
    } = new();

    /// <summary>How much of the solved pose is used: 0 = the animation, 1 = the IK.</summary>
    [Export(Range = "0,1,0.01")]
    public float Influence
    {
        get;
        set => field = Math.Clamp(value, 0f, 1f);
    } = 1f;

    /// <summary>The end also takes the target's global rotation (a planted foot staying flat).</summary>
    [Export]
    public bool UseTargetRotation { get; set; }

    /// <summary>The chain's first node (a hip, a shoulder).</summary>
    [ExportGroup("Nodes")]
    [Export]
    public NodePath Root
    {
        get;
        set
        {
            field = value;
            _resolved = false;
        }
    } = new();

    /// <summary>The chain's middle joint (a knee, an elbow), below <see cref="Root"/>.</summary>
    [Export]
    public NodePath Middle
    {
        get;
        set
        {
            field = value;
            _resolved = false;
        }
    } = new();

    /// <summary>The chain's end (an ankle, a wrist), below <see cref="Middle"/>.</summary>
    [Export]
    public NodePath End
    {
        get;
        set
        {
            field = value;
            _resolved = false;
        }
    } = new();

    /// <summary>The first bone, when the node is a child of a <see cref="Skeleton3D"/> (used instead of the nodes).</summary>
    [ExportGroup("Skeleton")]
    [Export]
    public string RootBone
    {
        get;
        set
        {
            field = value ?? "";
            _resolved = false;
        }
    } = "";

    /// <summary>The middle bone.</summary>
    [Export]
    public string MiddleBone
    {
        get;
        set
        {
            field = value ?? "";
            _resolved = false;
        }
    } = "";

    /// <summary>The end bone.</summary>
    [Export]
    public string EndBone
    {
        get;
        set
        {
            field = value ?? "";
            _resolved = false;
        }
    } = "";

    /// <summary>How far the chain's end was from the target after the last solve, in metres (0 before any).</summary>
    public float DistanceToTarget
    {
        get
        {
            Finish();
            return _distance;
        }
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _resolved = false;
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (Tree is { EditMode: true } && !IsSimulated)
            return;
        Solve();
    }

    /// <summary>Solves the chain now (it also runs every frame on its own).</summary>
    public void Solve()
    {
        Finish();
        if (!_resolved || (_skeleton is { } bones && bones.UpToDateBonesVersion != _bonesVersion))
            Resolve();
        if (_target is not { IsInsideTree: true } target || !ChainValid())
            return;
        if (_skeleton is { } skeleton)
        {
            // In the skeleton's space, from the nodes as they are now.
            var toSkeleton = skeleton.GlobalTransform.AffineInverse();
            _request = new IkRequest
            {
                Goal = toSkeleton * target.GlobalTransform.Origin,
                Pole = _pole is { IsInsideTree: true } poleNode ? toSkeleton * poleNode.GlobalTransform.Origin : null,
                Rotation = UseTargetRotation ? Quaternion.Normalize((toSkeleton * target.GlobalTransform).Basis.GetRotation()) : null,
                Weight = Influence,
            };
            _waits = true;
            skeleton.IkRequested(this);
            return;
        }

        // The animated input: a joint still at what the last solve wrote was not re-posed by the animation since.
        for (var j = 0; j < Joints; j++)
        {
            var rotation = _nodes[j]!.Rotation;
            if (_hasWritten && rotation == _written[j])
                _nodes[j]!.Rotation = _animated[j];
            else
                _animated[j] = rotation;
        }

        _hasWritten = false;
        var weight = Influence;
        if (weight <= 0f)
            return;

        var goal = target.GlobalTransform.Origin;
        var root = JointPosition(0);
        var pole = _pole is { IsInsideTree: true } p ? p.GlobalTransform.Origin - root : Vector3.Zero;
        var mid = JointPosition(1);
        var newMid = TwoBoneIk.SolveMid(root, mid, JointPosition(2), goal, pole, out var reached);
        Turn(0, mid - root, newMid - root, weight);
        mid = JointPosition(1);
        Turn(1, JointPosition(2) - mid, reached - mid, weight);
        if (UseTargetRotation)
        {
            var goalRotation = Quaternion.Normalize(target.GlobalTransform.Basis.GetRotation());
            SetJointRotation(2, Quaternion.Normalize(Quaternion.Slerp(JointRotation(2), goalRotation, weight)));
        }

        _distance = Vector3.Distance(JointPosition(2), goal);
        for (var j = 0; j < Joints; j++)
            _written[j] = _nodes[j]!.Rotation;
        _hasWritten = true;
    }

    // A solve that waits is worked out (with all others).
    private void Finish()
    {
        if (_waits)
            _skeleton!.FinishPose();
    }

    /// <summary>
    /// Solves the chain as asked for, on the skeleton's pose as it is, and leaves the matrices of other bones as they were. On any
    /// thread, while no other uses the skeleton.
    /// </summary>
    internal void SolveBones(Skeleton3D skeleton)
    {
        _waits = false;
        _chain.Solve(skeleton.UnfinishedPose, _request);
        _distance = _chain.Distance;
    }

    private void Resolve()
    {
        _resolved = true;
        _hasWritten = false;
        _target = Target.IsEmpty ? null : GetNodeOrNull<Node3D>(Target);
        _pole = Pole.IsEmpty ? null : GetNodeOrNull<Node3D>(Pole);
        _skeleton = null;
        Array.Clear(_nodes);
        if (Parent is Skeleton3D skeleton && RootBone.Length > 0)
        {
            _bonesVersion = skeleton.UpToDateBonesVersion;
            if (_chain.Find(skeleton.UnfinishedPose, RootBone, MiddleBone, EndBone, out var problem))
                _skeleton = skeleton;
            else
                Log.Warning($"[Animation] TwoBoneIk3D '{Name}': {problem}.");
            return;
        }

        _nodes[0] = Root.IsEmpty ? null : GetNodeOrNull<Node3D>(Root);
        _nodes[1] = Middle.IsEmpty ? null : GetNodeOrNull<Node3D>(Middle);
        _nodes[2] = End.IsEmpty ? null : GetNodeOrNull<Node3D>(End);
    }

    private bool ChainValid()
    {
        if (_skeleton is { } skeleton)
            return ReferenceEquals(Parent, skeleton);
        for (var j = 0; j < Joints; j++)
            if (_nodes[j] is not { IsInsideTree: true })
                return false;
        return true;
    }

    // Rotates joint j of a chain of nodes (globally, about itself) by `weight` of the shortest arc taking `from` to `to`.
    private void Turn(int j, Vector3 from, Vector3 to, float weight)
    {
        if (BoneChain.Arc(from, to, weight) is { } turn)
            SetJointRotation(j, Quaternion.Normalize(turn * JointRotation(j)));
    }

    private Vector3 JointPosition(int j) => _nodes[j]!.GlobalTransform.Origin;

    private Quaternion JointRotation(int j) => Quaternion.Normalize(_nodes[j]!.GlobalTransform.Basis.GetRotation());

    private void SetJointRotation(int j, Quaternion global)
    {
        var node = _nodes[j]!;
        var parent = node.ParentNode3D is { } p ? Quaternion.Normalize(p.GlobalTransform.Basis.GetRotation()) : Quaternion.Identity;
        node.Rotation = Quaternion.Normalize(Quaternion.Conjugate(parent) * global);
    }
}
