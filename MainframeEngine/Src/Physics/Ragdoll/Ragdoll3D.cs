using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A rigid-part ragdoll (ADR 0212): its <b>direct</b> <see cref="RigidBody3D"/> children are the parts, joined by
/// ordinary joint nodes (<see cref="ConeTwistJoint3D"/> shoulders, <see cref="HingeJoint3D"/> knees, …) under it. While
/// not simulating, a part is kinematic and follows its node (an <see cref="AnimationPlayer"/> or code moves it; it pushes
/// what it touches); <see cref="StartSimulation()"/> makes the parts dynamic, carrying the velocity of their last kinematic
/// move into the fall, and <see cref="StopSimulation()"/> holds them kinematic where they are. Both take a list of parts
/// to simulate one leg while the rest stays animated.
/// </summary>
/// <remarks>
/// Parts are flat siblings: a parent's physics pose write would teleport nested dynamic bodies. Put visuals under each
/// part. The parts' <see cref="RigidBody3D.Mode"/> is not changed (the scene saves what was authored); the ragdoll holds
/// them kinematic at run time. Joints between two kinematic parts wait in Jitter2 and come back, at their authored
/// frames and limits, when the simulation starts. Moving the ragdoll node moves the parts with it (kinematic: smoothly;
/// simulating: a teleport).
/// <para>
/// Drives (ADR 0311, Unreal's physical animation): while a part simulates, writes to its own position or rotation (code,
/// an <see cref="AnimationPlayer"/> that keeps playing) do not move it: they are its animated pose. With
/// <see cref="DriveStrength"/> above 0, every joint between two parts pulls their relative rotation towards the animated
/// one, and with <see cref="HoldStrength"/> above 0, <see cref="HoldPart"/> is pulled towards its animated world pose.
/// Both are soft constraints in the solver, capped by a torque or force; fading a strength down and up again buckles a
/// limb and recovers it. Use <see cref="RigidBody3D.Teleport"/> to move a simulating part. The ragdoll writes the
/// physics pose back at a high <see cref="Node.ProcessPriority"/> (after <see cref="AnimationPlayer"/>).
/// </para>
/// </remarks>
[EditorIcon("bone", Family = EditorIconFamily.Physics)]
public class Ragdoll3D : Node3D
{
    private static int s_groups;
    private int _group;
    private bool _ready;
    private bool _live; // not in the editor's edit mode: drives exist and simulating parts keep their animated pose
    private PartDrive[] _drives = [];
    private BoneDrive3D? _hold;
    private RigidBody3D? _holdBody;

    private readonly record struct PartDrive(BoneDrive3D Drive, RigidBody3D A, RigidBody3D B);

    public Ragdoll3D()
    {
        ProcessPriority = 1000; // after the AnimationPlayer has posed the parts
    }

    /// <summary>Some parts are dynamic (simulated). Setting it starts or stops every part.</summary>
    [Export]
    public bool Simulating
    {
        get;
        set
        {
            if (field == value)
                return;
            if (!_ready)
            {
                field = value; // applied in OnReady
                return;
            }

            if (value)
                StartSimulation();
            else
                StopSimulation();
        }
    }

    /// <summary>The parts never collide with each other (joined or not), whatever their layers.</summary>
    [Export]
    public bool ExcludePartCollisions
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            if (_ready)
                ApplyGroup();
        }
    } = true;

    /// <summary>
    /// How strongly each joint pulls its simulating parts towards their animated relative rotation, 0–1 (scales
    /// <see cref="DriveFrequency"/> and <see cref="DriveMaxTorque"/>). 0 is a passive ragdoll. Fade it to go limp.
    /// </summary>
    [ExportGroup("Drive")]
    [Export(Range = "0,1,0.01")]
    public float DriveStrength
    {
        get;
        set => field = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>The drives' frequency in Hz at full strength: higher is stiffer (stiffness = inertia × (2π·frequency)²).</summary>
    [Export(Range = "0,120,0.1")]
    public float DriveFrequency
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 30f;

    /// <summary>The drives' damping ratio (1: critically damped).</summary>
    [Export(Range = "0,10,0.01")]
    public float DriveDampingRatio
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 1f;

    /// <summary>The most torque a drive applies at full strength (N·m).</summary>
    [Export(Range = "0,100000,1")]
    public float DriveMaxTorque
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 200f;

    /// <summary>
    /// How strongly <see cref="HoldPart"/>, while it simulates, is held at its animated world pose, 0–1. 0 lets it fall;
    /// with a held torso the ragdoll stays up while its limbs react.
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float HoldStrength
    {
        get;
        set => field = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>The part the hold pulls (empty: the first part).</summary>
    [Export]
    public NodePath HoldPart
    {
        get;
        set
        {
            field = value;
            if (_ready && _live)
                PointHold();
        }
    } = new();

    /// <summary>The hold's frequency in Hz at full strength (stiffness = mass × (2π·frequency)²).</summary>
    [Export(Range = "0,120,0.1")]
    public float HoldFrequency
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 15f;

    /// <summary>The hold's damping ratio.</summary>
    [Export(Range = "0,10,0.01")]
    public float HoldDampingRatio
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 1f;

    /// <summary>The most force the hold applies at full strength (N).</summary>
    [Export(Range = "0,1000000,1")]
    public float HoldMaxForce
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 2000f;

    /// <summary>The most torque the hold applies at full strength (N·m).</summary>
    [Export(Range = "0,100000,1")]
    public float HoldMaxTorque
    {
        get;
        set => field = MathF.Max(0f, value);
    } = 500f;

    /// <summary>The simulation started: the first parts became dynamic (<see cref="StartSimulation()"/>).</summary>
    [Signal]
    public event Action? SimulationStarted;

    /// <summary>The simulation stopped: the last dynamic parts were held (<see cref="StopSimulation()"/>).</summary>
    [Signal]
    public event Action? SimulationStopped;

    /// <summary>Adds the parts (the direct <see cref="RigidBody3D"/> children) to <paramref name="results"/>; returns how many.</summary>
    public int GetParts(List<RigidBody3D> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var count = 0;
        for (var i = 0; i < ChildCount; i++)
        {
            if (GetChild(i) is RigidBody3D part)
            {
                results.Add(part);
                count++;
            }
        }

        return count;
    }

    /// <summary>Makes every part dynamic, each keeping the velocity of its last kinematic move. Raises <see cref="SimulationStarted"/>.</summary>
    public void StartSimulation() => SetSimulation([], simulate: true, all: true);

    /// <summary>
    /// Makes <paramref name="parts"/> dynamic, each keeping the velocity of its last kinematic move; the others keep
    /// following their nodes. Raises <see cref="SimulationStarted"/> if no part was simulating.
    /// </summary>
    public void StartSimulation(ReadOnlySpan<RigidBody3D> parts) => SetSimulation(parts, simulate: true, all: false);

    /// <summary>Holds every part kinematic where it is (they follow their nodes again). Raises <see cref="SimulationStopped"/>.</summary>
    public void StopSimulation() => SetSimulation([], simulate: false, all: true);

    /// <summary>Holds <paramref name="parts"/> kinematic where they are. Raises <see cref="SimulationStopped"/> if no part is left simulating.</summary>
    public void StopSimulation(ReadOnlySpan<RigidBody3D> parts) => SetSimulation(parts, simulate: false, all: false);

    /// <summary>The part is dynamic (simulated).</summary>
    public bool IsPartSimulating(RigidBody3D part)
    {
        CheckPart(part);
        return _ready ? !part.HeldKinematic : Simulating;
    }

    /// <summary>Applies an impulse (N·s, world space) to one of the parts, at <paramref name="position"/> or its centre of mass.</summary>
    public void ApplyImpulse(RigidBody3D part, Vector3 impulse, Vector3? position = null)
    {
        CheckPart(part);
        part.ApplyImpulse(impulse, position);
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        ChildEnteredTree += OnChildEnteredTree;
        ChildExitingTree += OnChildExitingTree;
    }

    protected override void OnExitTree()
    {
        ChildEnteredTree -= OnChildEnteredTree;
        ChildExitingTree -= OnChildExitingTree;
        base.OnExitTree();
    }

    // A part that leaves (removed, reparented, or the whole ragdoll leaving the tree) is an ordinary body again: holding
    // and the exclusion group are the ragdoll's state, which game code cannot clear. A part that comes back (or the
    // ragdoll re-entering with its parts) picks the state up again in OnChildEnteredTree.
    private void OnChildExitingTree(Node child)
    {
        if (child is not RigidBody3D part)
            return;
        part.KeepsAnimatedPose = false;
        part.ExclusionGroup = 0;
        part.HeldKinematic = false;
    }

    // A part added after the ragdoll is ready joins in the ragdoll's current state.
    private void OnChildEnteredTree(Node child)
    {
        if (!_ready || child is not RigidBody3D part)
            return;
        part.ExclusionGroup = ExcludePartCollisions ? _group : 0;
        part.HeldKinematic = !Simulating;
        part.KeepsAnimatedPose = _live && Simulating;
    }

    protected override void OnReady()
    {
        base.OnReady();
        if (_group == 0)
            _group = Interlocked.Increment(ref s_groups);
        _live = !(Tree is { EditMode: true } && !IsSimulated);
        ApplyGroup();
        if (_live)
            CreateDrives();
        // The initial state, without signals: the parts are held kinematic unless the ragdoll starts simulating.
        SetSimulation([], Simulating, all: true);
        _ready = true;
    }

    protected override void OnPhysicsProcess(float delta)
    {
        if (!_ready || !_live || !Simulating)
            return;
        RestorePhysicsPoses(); // before the step: a ragdoll moved since is teleported with its parts
        UpdateDrives();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (_ready && _live && Simulating)
            RestorePhysicsPoses(); // what is drawn is the physics pose, not the animated one
    }

    private void RestorePhysicsPoses()
    {
        for (var i = 0; i < ChildCount; i++)
            if (GetChild(i) is RigidBody3D part)
                part.RestorePhysicsPose();
    }

    // The drive targets from the animated poses, every step while simulating (a strength of 0 turns the force off). A
    // kinematic part's animated pose is its node's; a simulating part's is what was last written to its node. Parts are
    // siblings, so their relative rotation needs no world transform.
    private void UpdateDrives()
    {
        var strength = DriveStrength;
        foreach (var d in _drives)
        {
            if (!ReferenceEquals(d.A.Parent, this) || !ReferenceEquals(d.B.Parent, this) || (d.A.HeldKinematic && d.B.HeldKinematic))
            {
                d.Drive.Stop();
                continue;
            }

            var target = Quaternion.Normalize(Quaternion.Conjugate(AnimatedRotation(d.A)) * AnimatedRotation(d.B));
            d.Drive.Drive(target, Vector3.Zero, DriveFrequency * strength, DriveDampingRatio, DriveMaxTorque * strength, 0f, 0f, 0f);
        }

        if (_hold is not { } hold)
            return;
        if (_holdBody is not { HeldKinematic: false } body || !ReferenceEquals(body.Parent, this))
        {
            hold.Stop();
            return;
        }

        (GlobalTransform * Transform3D.FromTrs(body.AnimatedPosition, body.AnimatedRotation, Vector3.One)).Decompose(out var position, out var rotation, out _);
        var h = HoldStrength;
        hold.Drive(Quaternion.Normalize(rotation), position, HoldFrequency * h, HoldDampingRatio, HoldMaxTorque * h, HoldFrequency * h, HoldDampingRatio,
            HoldMaxForce * h);
    }

    private static Quaternion AnimatedRotation(RigidBody3D part) => part.HeldKinematic ? part.Rotation : part.AnimatedRotation;

    private void StopDrives()
    {
        foreach (var d in _drives)
            d.Drive.Stop();
        _hold?.Stop();
    }

    private void SetSimulation(ReadOnlySpan<RigidBody3D> parts, bool simulate, bool all)
    {
        foreach (var part in parts)
            CheckPart(part); // before changing anything
        var was = _ready && Simulating;
        if (all)
        {
            for (var i = 0; i < ChildCount; i++)
                if (GetChild(i) is RigidBody3D part)
                    Apply(part, simulate);
        }
        else
        {
            foreach (var part in parts)
                Apply(part, simulate);
        }

        var any = simulate;
        if (!all) // with every part, the ragdoll's state is the one asked for, even before it has parts
        {
            any = false;
            for (var i = 0; i < ChildCount && !any; i++)
                any = GetChild(i) is RigidBody3D { HeldKinematic: false };
        }

        SetSimulating(any);
        if (!any)
            StopDrives();
        if (!_ready)
            return;
        if (any && !was)
            SimulationStarted?.Invoke();
        else if (!any && was)
            SimulationStopped?.Invoke();
    }

    private void Apply(RigidBody3D part, bool simulate)
    {
        if (simulate)
        {
            if (_ready && !part.HeldKinematic)
                return;
            var linear = Vector3.Zero;
            var angular = Vector3.Zero;
            part.Record?.GetBodyVelocity(out linear, out angular);
            part.HeldKinematic = false;
            part.LinearVelocity = linear;
            part.AngularVelocity = angular;
            part.KeepsAnimatedPose = _live;
            return;
        }

        if (_ready && part.HeldKinematic)
            return;
        part.KeepsAnimatedPose = false; // the physics pose back first: it is held where it is
        part.HeldKinematic = true;
        part.LinearVelocity = Vector3.Zero; // a kinematic velocity would keep moving it
        part.AngularVelocity = Vector3.Zero;
    }

    private void CheckPart(RigidBody3D part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!ReferenceEquals(part.Parent, this))
            throw new ArgumentException($"'{part.Name}' is not a part of the ragdoll '{Name}'.", nameof(part));
    }

    private void SetSimulating(bool value)
    {
        var ready = _ready;
        _ready = false; // the property setter only stores while not ready
        Simulating = value;
        _ready = ready;
    }

    private void ApplyGroup()
    {
        for (var i = 0; i < ChildCount; i++)
            if (GetChild(i) is RigidBody3D part)
                part.ExclusionGroup = ExcludePartCollisions ? _group : 0;
    }

    // One drive per joint between two parts (an internal joint node, no owner: not saved, not in the editor's tree),
    // anchored at the joint with frames from the ready pose, and the hold. They stay off until a strength is above 0.
    private void CreateDrives()
    {
        var joints = new List<Joint3D>();
        CollectJoints(this, joints);
        var drives = new List<PartDrive>();
        foreach (var joint in joints)
        {
            if (joint.GetNodeOrNull<RigidBody3D>(joint.NodeA) is not { } a || joint.GetNodeOrNull<RigidBody3D>(joint.NodeB) is not { } b ||
                !ReferenceEquals(a.Parent, this) || !ReferenceEquals(b.Parent, this) || ReferenceEquals(a, b))
                continue;
            var drive = new BoneDrive3D { Name = joint.Name + "Drive" };
            AddChild(drive);
            drive.NodeA = "../" + a.Name;
            drive.NodeB = "../" + b.Name;
            drive.UseAuthoredFrames(a, Unscaled(a.GlobalTransform), b, Unscaled(b.GlobalTransform), Unscaled(joint.GlobalTransform));
            drives.Add(new PartDrive(drive, a, b));
        }

        _drives = [.. drives];
        _hold = new BoneDrive3D { Name = "HoldDrive" };
        AddChild(_hold);
        PointHold();
    }

    private void PointHold()
    {
        if (_hold is not { } hold)
            return;
        hold.Stop();
        _holdBody = HoldPart.IsEmpty ? FirstPart() : GetNodeOrNull<RigidBody3D>(HoldPart);
        if (_holdBody is { } body && !ReferenceEquals(body.Parent, this))
        {
            Log.Warning($"[Physics] Ragdoll3D '{Name}': HoldPart '{HoldPart}' is not one of its parts.");
            _holdBody = null;
        }

        hold.NodeB = _holdBody is { } held ? "../" + held.Name : new NodePath();
        if (_holdBody is { } part)
        {
            var pose = Unscaled(part.GlobalTransform);
            hold.UseAuthoredFrames(null, Transform3D.Identity, part, pose, pose);
        }
    }

    private RigidBody3D? FirstPart()
    {
        for (var i = 0; i < ChildCount; i++)
            if (GetChild(i) is RigidBody3D part)
                return part;
        return null;
    }

    private static void CollectJoints(Node node, List<Joint3D> joints)
    {
        for (var i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (child is BoneDrive3D)
                continue;
            if (child is Joint3D joint)
                joints.Add(joint);
            CollectJoints(child, joints);
        }
    }

    private static Transform3D Unscaled(in Transform3D transform)
    {
        transform.Decompose(out var position, out var rotation, out _);
        return Transform3D.FromTrs(position, Quaternion.Normalize(rotation), Vector3.One);
    }
}
