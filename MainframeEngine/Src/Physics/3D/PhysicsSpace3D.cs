using System.Buffers;
using System.Numerics;
using Jitter2;
using Jitter2.Collision;
using Jitter2.Collision.Shapes;
using Jitter2.DataStructures;
using Jitter2.Dynamics;
using Jitter2.LinearMath;

namespace MainframeEngine;

/// <summary>The physics state of one collision object in a <see cref="PhysicsSpace3D"/>.</summary>
internal sealed class BodyRecord3D(CollisionObject3D node, PhysicsSpace3D space, long sequence)
{
    public readonly CollisionObject3D Node = node;
    public readonly PhysicsSpace3D Space = space;
    public readonly long Sequence = sequence;
    public PhysicsBodyKind Kind;
    public RigidBody? Body;
    public uint Layer;
    public uint Mask;

    /// <summary>Bodies with the same non-zero group never collide (a ragdoll's parts, ADR 0212).</summary>
    public int Group;
    public bool Removed;
    public bool TransformDirty;
    public bool ShapesDirty;
    public bool InDirtyList;

    /// <summary>A kinematic move that waits for the step (it is in the space's list of them).</summary>
    public bool MoveWaits;
    public bool Interpolated;
    public bool RenderAtCurrent = true;
    public bool HasTarget;
    public bool WasSleeping;
    public bool LoggedConcave;
    public readonly List<RigidBodyShape> Shapes = [];
    public Vector3 Scale = Vector3.One;
    public Vector3 PreviousPosition, CurrentPosition, TargetPosition;
    public Quaternion PreviousRotation = Quaternion.Identity, CurrentRotation = Quaternion.Identity, TargetRotation = Quaternion.Identity;
    public Vector3 KinematicVelocity, KinematicAngularVelocity;

    /// <summary>
    /// While <see cref="RenderAtCurrent"/> is false: the interpolated pose the node was given (world), and the local pose
    /// that left on the node. A node whose local pose is still that one was moved by an ancestor, not written itself.
    /// </summary>
    public Vector3 RenderPosition, RenderLocalPosition;
    public Quaternion RenderRotation = Quaternion.Identity, RenderLocalRotation = Quaternion.Identity;

    /// <summary>A kinematic body's velocities in its last step (what reached a node-set target, or its own velocity), G13.5.</summary>
    public Vector3 StepVelocity, StepAngularVelocity;

    /// <summary>The last step moved this kinematic body to a target its node set (not by its own velocity).</summary>
    public bool MovedByTarget;

    /// <summary>Touching bodies (contact monitor) or overlapping bodies (area), with the step they were last seen.</summary>
    public Dictionary<BodyRecord3D, long>? Overlaps;

    /// <summary>Overlapping monitorable areas (area only), with the step they were last seen.</summary>
    public Dictionary<BodyRecord3D, long>? AreaOverlaps;

    /// <summary>World bounds of the area's shapes as of the current step's scan (area only).</summary>
    public JBoundingBox AreaBounds;

    /// <summary>Joints created on this body (ADR 0211); removing the body destroys them and they wait for it to return.</summary>
    public List<JointRecord3D>? Joints;

    /// <summary>
    /// Bodies this one must not collide with (joints with <c>ExcludeNodesFromCollision</c>). Replaced, never mutated, on
    /// the main thread between steps: the broad-phase filter reads it on Jitter2's worker threads.
    /// </summary>
    public BodyRecord3D[]? Excluded;

    public bool IsMoving => Kind is PhysicsBodyKind.Dynamic or PhysicsBodyKind.Kinematic or PhysicsBodyKind.Character;

    // ---- state the nodes read and write --------------------------------------------------------------------------

    public Vector3 GetLinearVelocity() => Kind switch
    {
        PhysicsBodyKind.Dynamic => Body!.Velocity.ToNumerics(),
        PhysicsBodyKind.Kinematic => MovedByTarget ? StepVelocity : KinematicVelocity,
        _ => Vector3.Zero,
    };

    /// <summary>The Jitter2 body's velocities: for a kinematic body moved by its node, what reached the last target.</summary>
    public void GetBodyVelocity(out Vector3 linear, out Vector3 angular)
    {
        linear = Body?.Velocity.ToNumerics() ?? Vector3.Zero;
        angular = Body?.AngularVelocity.ToNumerics() ?? Vector3.Zero;
    }

    public Vector3 GetAngularVelocity() => Kind switch
    {
        PhysicsBodyKind.Dynamic => Body!.AngularVelocity.ToNumerics(),
        PhysicsBodyKind.Kinematic => MovedByTarget ? StepAngularVelocity : KinematicAngularVelocity,
        _ => Vector3.Zero,
    };

    /// <summary>
    /// How far a point riding this body (a character on a platform, G13.5) moves in the coming step of
    /// <paramref name="delta"/> seconds: a kinematic body's node already moved this step carries the point rigidly to its
    /// new pose; otherwise the body's velocities of its last step (dynamic: its current ones) turn and move it. Static
    /// bodies, areas and characters carry nothing.
    /// </summary>
    public Vector3 PlatformDisplacement(Vector3 point, float delta)
    {
        if (Removed || delta <= 0f)
            return Vector3.Zero;
        Vector3 linear, angular;
        switch (Kind)
        {
            case PhysicsBodyKind.Kinematic:
                Node.GlobalTransform.Decompose(out var position, out var rotation, out _);
                if (Vector3.DistanceSquared(position, CurrentPosition) > 1e-12f || !RotationsEqual(rotation, CurrentRotation))
                {
                    var local = Vector3.Transform(point - CurrentPosition, Quaternion.Conjugate(CurrentRotation));
                    return Vector3.Transform(local, rotation) + position - point;
                }

                linear = MovedByTarget ? StepVelocity : KinematicVelocity;
                angular = MovedByTarget ? StepAngularVelocity : KinematicAngularVelocity;
                break;
            case PhysicsBodyKind.Dynamic:
                linear = Body!.Velocity.ToNumerics();
                angular = Body.AngularVelocity.ToNumerics();
                break;
            default:
                return Vector3.Zero;
        }

        var offset = point - CurrentPosition;
        var angle = angular.Length() * delta;
        var turned = angle > 1e-9f ? Vector3.Transform(offset, Quaternion.CreateFromAxisAngle(Vector3.Normalize(angular), angle)) : offset;
        return turned - offset + linear * delta;
    }

    internal static bool RotationsEqual(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(a, b)) > 1f - 1e-9f;

    public void SetLinearVelocity(Vector3 velocity)
    {
        if (Kind == PhysicsBodyKind.Dynamic)
            Body!.Velocity = velocity.ToJ();
        else if (Kind == PhysicsBodyKind.Kinematic)
        {
            KinematicVelocity = velocity;
            MovedByTarget = false;
        }
    }

    public void SetAngularVelocity(Vector3 velocity)
    {
        if (Kind == PhysicsBodyKind.Dynamic)
            Body!.AngularVelocity = velocity.ToJ();
        else if (Kind == PhysicsBodyKind.Kinematic)
        {
            KinematicAngularVelocity = velocity;
            MovedByTarget = false;
        }
    }

    public bool IsSleeping => Kind == PhysicsBodyKind.Dynamic && Body is { IsActive: false };

    public void ApplyForce(Vector3 force, Vector3? position)
    {
        if (Kind != PhysicsBodyKind.Dynamic || Body is not { } body)
            return;
        if (position is { } at)
            body.AddForce(force.ToJ(), at.ToJ());
        else
            body.AddForce(force.ToJ());
    }

    public void ApplyImpulse(Vector3 impulse, Vector3? position)
    {
        if (Kind != PhysicsBodyKind.Dynamic || Body is not { } body)
            return;
        if (position is { } at)
            body.ApplyImpulse(impulse.ToJ(), at.ToJ());
        else
            body.ApplyImpulse(impulse.ToJ());
    }

    public void ApplyTorque(Vector3 torque)
    {
        if (Kind != PhysicsBodyKind.Dynamic || Body is not { } body)
            return;
        body.Torque += torque.ToJ();
        body.SetActivationState(true);
    }

    /// <summary>Moves the body (and node) to a pose now and restarts interpolation from it.</summary>
    public void Teleport(Vector3 position, Quaternion rotation)
    {
        rotation = Quaternion.Normalize(rotation);
        Node.ApplyPhysicsPose(position, rotation, Scale);
        if (Body is { } body)
        {
            body.Position = position.ToJ();
            body.Orientation = rotation.ToJ();
            if (Kind != PhysicsBodyKind.Static)
                body.SetActivationState(true);
        }

        TransformDirty = false;
        HasTarget = false;
        PreviousPosition = CurrentPosition = position;
        PreviousRotation = CurrentRotation = rotation;
        RenderAtCurrent = true;
    }

    /// <summary>Layer or mask changed on the node.</summary>
    public void OnFilterChanged()
    {
        Layer = Node.CollisionLayer;
        Mask = Node.CollisionMask;
        Group = Node.ExclusionGroup;
        if (Body is { } body)
        {
            // Jitter2 keeps resting contacts until they break: drop them so the new filter applies now.
            PhysicsSpace3D.WakeTouching(body);
            body.ClearContactCache();
            if (Kind != PhysicsBodyKind.Static)
                body.SetActivationState(true);
        }
    }

    /// <summary>The node's physics material (or its values) changed.</summary>
    public void ApplyMaterial()
    {
        if (Body is not { } body)
            return;
        var material = Node switch
        {
            RigidBody3D rigid => rigid.PhysicsMaterial,
            StaticBody3D stat => stat.PhysicsMaterial,
            _ => null,
        };
        body.Friction = material?.Friction ?? PhysicsMaterial.DefaultFriction;
        body.Restitution = material?.Bounce ?? 0f;
    }

    /// <summary>Adds the overlapping/touching nodes to <paramref name="results"/>.</summary>
    public int GetOverlaps(List<Node3D> results)
    {
        if (Overlaps is not { } overlaps)
            return 0;
        foreach (var other in overlaps.Keys)
            results.Add(other.Node);
        return overlaps.Count;
    }
}

/// <summary>
/// One Jitter2 world: the physics side of a <see cref="World3D"/>, owned by the <see cref="PhysicsServer3D"/>. Holds
/// the bodies of the collision objects in that world, steps them, writes poses back to the nodes, interpolates them
/// for rendering and queues contact/area/sleep signals, dispatched on the main thread after each step.
/// </summary>
/// <remarks>Not thread-safe: nodes and queries use it from the main thread; Jitter2 may use its worker pool inside a step.</remarks>
public sealed partial class PhysicsSpace3D : IDisposable
{
    private readonly World _world;
    private readonly PhysicsSettings3D _settings;
    private readonly List<BodyRecord3D> _records = [];
    private readonly List<BodyRecord3D> _dirty = [];
    private readonly List<BodyRecord3D> _waitingMoves = []; // kinematic moves: a query does not go through them again
    private readonly List<BodyRecord3D> _moving = [];
    private readonly List<BodyRecord3D> _areas = [];
    private readonly List<BodyRecord3D> _monitors = [];
    private readonly List<BodyRecord3D> _gravityScaled = [];
    private List<PhysicsEvent<BodyRecord3D>> _events = [];
    private List<PhysicsEvent<BodyRecord3D>> _dispatching = [];
    private readonly Dictionary<RigidBodyShape, CollisionShape3D> _shapeOwners = [];
    private readonly List<RigidBodyShape> _shapeScratch = [];
    private readonly List<IDynamicTreeProxy> _proxies = [];
    private readonly QueryFilters _filters;
    private int _dispatchIndex = -1;
    private long _sequence;
    private long _step;
    private float _delta = 1f / 60f;
    private bool _disposed;

    internal PhysicsSpace3D(SceneViewport viewport, PhysicsSettings3D settings)
    {
        Viewport = viewport;
        _settings = settings;
        _world = new World
        {
            Gravity = settings.Gravity.ToJ(),
            SubstepCount = settings.SubstepCount,
            SolverIterations = (settings.SolverIterations, settings.RelaxationIterations),
            AllowDeactivation = settings.AllowDeactivation,
            BroadPhaseFilter = new LayerFilter(),
            SolveMode = settings.Deterministic ? SolveMode.Deterministic : SolveMode.Regular,
        };
        _world.NarrowPhaseFilter = new SphereContactFilter(_world, _world.NarrowPhaseFilter);
        _filters = new QueryFilters();
        World3D.PhysicsSpace = this;
    }

    /// <summary>The viewport whose world this space simulates (debug lines go to its batch).</summary>
    public SceneViewport Viewport { get; }

    public World3D World3D => Viewport.World3D;

    /// <summary>Collision objects in the space.</summary>
    public int ObjectCount => _records.Count;

    /// <summary>Bodies currently awake (simulated).</summary>
    public int ActiveBodyCount => Math.Max(0, _world.RigidBodies.ActiveCount);

    /// <summary>Physics steps run so far.</summary>
    public long StepCount => _step;

    /// <summary>Gravity in m/s².</summary>
    public Vector3 Gravity
    {
        get => _world.Gravity.ToNumerics();
        set => _world.Gravity = value.ToJ();
    }

    /// <summary>Queries against this space (also <see cref="World3D.DirectSpaceState"/>).</summary>
    public PhysicsDirectSpaceState3D DirectSpaceState => World3D.DirectSpaceState;

    internal DynamicTree Tree => _world.DynamicTree;

    /// <summary>
    /// Test hook: when set, bytes allocated on this thread inside <c>World.Step</c> (Jitter2's own; its worker pool
    /// occasionally allocates a few bytes when stepping multi-threaded) are added to <see cref="LibraryAllocatedBytes"/>.
    /// </summary>
    internal static bool MeasureLibraryAllocations { get; set; }

    internal long LibraryAllocatedBytes { get; private set; }

    // ------------------------------------------------------------------------------------------------------------
    // Objects
    // ------------------------------------------------------------------------------------------------------------

    internal void AddObject(CollisionObject3D node)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var record = new BodyRecord3D(node, this, ++_sequence)
        {
            Kind = node.Kind,
            Layer = node.CollisionLayer,
            Mask = node.CollisionMask,
            Group = node.ExclusionGroup,
        };
        node.Record = record;
        _records.Add(record);

        node.GlobalTransform.Decompose(out var position, out var rotation, out var scale);
        record.Scale = scale;
        record.PreviousPosition = record.CurrentPosition = position;
        record.PreviousRotation = record.CurrentRotation = rotation;

        if (record.Kind != PhysicsBodyKind.Area)
        {
            var body = _world.CreateRigidBody();
            body.Tag = record;
            body.Position = position.ToJ();
            body.Orientation = rotation.ToJ();
            record.Body = body;
            ApplyKind(record);
            ApplyProperties(record);
            record.ApplyMaterial();
            if (node is RigidBody3D rigid && record.Kind == PhysicsBodyKind.Dynamic)
            {
                if (rigid.InitialLinearVelocity != Vector3.Zero)
                    body.Velocity = rigid.InitialLinearVelocity.ToJ();
                if (rigid.InitialAngularVelocity != Vector3.Zero)
                    body.AngularVelocity = rigid.InitialAngularVelocity.ToJ();
            }
            else if (node is RigidBody3D kinematic)
            {
                record.KinematicVelocity = kinematic.InitialLinearVelocity;
                record.KinematicAngularVelocity = kinematic.InitialAngularVelocity;
            }
        }

        UpdateMembership(record);
        MarkShapesDirty(record);
        _retryPendingJoints |= _joints.Count > 0; // a joint may be waiting for this body
    }

    internal void RemoveObject(BodyRecord3D record)
    {
        if (record.Removed)
            return;
        record.Removed = true;
        record.Node.Record = null;
        _records.Remove(record);
        _moving.Remove(record);
        _areas.Remove(record);
        _monitors.Remove(record);
        _gravityScaled.Remove(record);

        DetachJoints(record);
        if (record.Body is { } body)
        {
            foreach (var shape in record.Shapes)
                _shapeOwners.Remove(shape);
            WakeTouching(body);
            if (!_disposed)
                _world.Remove(body);
            record.Body = null;
        }

        record.Shapes.Clear();
        record.Overlaps = null;
        record.AreaOverlaps = null;
        EmitExitsForRemoved(record);
    }

    // Areas containing the removed body or area and monitors touching it get BodyExited/AreaExited now (Godot semantics).
    private void EmitExitsForRemoved(BodyRecord3D removed)
    {
        var count = _areas.Count + _monitors.Count;
        if (count == 0)
            return;
        var removedArea = removed.Node as Area3D;
        var receivers = ArrayPool<BodyRecord3D>.Shared.Rent(count);
        var n = 0;
        try
        {
            // An overlap whose "entered" signal is still queued in this dispatch was never reported: drop it silently
            // (the queued enter is skipped too), so entered/exited always pair up.
            foreach (var area in _areas)
                if ((removedArea is null ? area.Overlaps : area.AreaOverlaps) is { } overlaps && overlaps.Remove(removed) &&
                    !IsEnterPending(area, removed))
                    receivers[n++] = area;
            foreach (var monitor in _monitors)
                if (monitor.Overlaps is { } touching && touching.Remove(removed) && !IsEnterPending(monitor, removed))
                    receivers[n++] = monitor;
            for (var i = 0; i < n; i++)
            {
                if (receivers[i].Removed)
                    continue;
                if (removedArea is null)
                    receivers[i].Node.EmitBodyExited(removed.Node);
                else
                    ((Area3D)receivers[i].Node).EmitAreaExited(removedArea);
            }
        }
        finally
        {
            Array.Clear(receivers, 0, n);
            ArrayPool<BodyRecord3D>.Shared.Return(receivers);
        }
    }

    private bool IsEnterPending(BodyRecord3D receiver, BodyRecord3D other)
    {
        // Not yet dispatched: everything after the current dispatch index, plus anything queued and not dispatched.
        for (var i = _dispatchIndex + 1; i < _dispatching.Count; i++)
            if (IsEnter(_dispatching[i], receiver, other))
                return true;

        foreach (var e in _events)
            if (IsEnter(e, receiver, other))
                return true;
        return false;
    }

    private static bool IsEnter(in PhysicsEvent<BodyRecord3D> e, BodyRecord3D receiver, BodyRecord3D other) =>
        e.Kind is PhysicsEventKind.ContactEntered or PhysicsEventKind.AreaEntered or PhysicsEventKind.AreaAreaEntered &&
        e.Receiver == receiver && e.Other == other;

    internal void MarkTransformDirty(BodyRecord3D record)
    {
        record.TransformDirty = true;
        if (!record.MoveWaits || !WaitsForStep(record))
            AddDirty(record);
    }

    internal void MarkShapesDirty(BodyRecord3D record)
    {
        record.ShapesDirty = true;
        AddDirty(record);
    }

    private void AddDirty(BodyRecord3D record)
    {
        if (record.InDirtyList || record.Removed)
            return;
        record.InDirtyList = true;
        _dirty.Add(record);
    }


    internal void OnKindChanged(BodyRecord3D record)
    {
        var wasMoving = record.IsMoving;
        record.Kind = record.Node.Kind;
        if (record.Body is not null)
        {
            ApplyKind(record);
            ApplyProperties(record);
            record.ShapesDirty = true; // mass (dynamic) or concave-shape eligibility may have changed
            AddDirty(record);
            OnJointBodyKindChanged(record);
        }

        UpdateMembership(record);
        if (record.IsMoving && !wasMoving)
        {
            // Simulated again (unfrozen): interpolation starts where the body is, not from a pose before it stopped.
            record.PreviousPosition = record.CurrentPosition;
            record.PreviousRotation = record.CurrentRotation;
        }
        else if (!record.IsMoving && !record.RenderAtCurrent && !record.TransformDirty)
        {
            // No longer simulated (frozen static): show the physics pose, not the interpolated one a step behind.
            record.Node.ApplyPhysicsPose(record.CurrentPosition, record.CurrentRotation, record.Scale);
            record.RenderAtCurrent = true;
        }
    }

    internal void OnBodyPropertiesChanged(BodyRecord3D record)
    {
        if (record.Body is not null)
            ApplyProperties(record);
        UpdateMembership(record);
    }


    internal void OnContactMonitorChanged(BodyRecord3D record)
    {
        // Turning the monitor off ends the reported contacts: their exits are queued for the next dispatch (pairs
        // whose enter is still pending are dropped with it), so entered/exited stay paired.
        if (record.Overlaps is { } touching)
        {
            foreach (var other in touching.Keys)
                if (!IsEnterPending(record, other))
                    _events.Add(new PhysicsEvent<BodyRecord3D>(PhysicsEventKind.ContactExited, record, other, record.Sequence, other.Sequence));
        }

        record.Overlaps = null;
        UpdateMembership(record);
    }

    internal void OnInterpolationChanged(BodyRecord3D record)
    {
        UpdateMembership(record);
        if (!record.Interpolated && !record.RenderAtCurrent && !record.TransformDirty)
        {
            record.Node.ApplyPhysicsPose(record.CurrentPosition, record.CurrentRotation, record.Scale);
            record.RenderAtCurrent = true;
        }
    }

    private void UpdateMembership(BodyRecord3D record)
    {
        // A body held kinematic by a ragdoll follows its node every frame: interpolating it would render it a step
        // behind, and the next node move would start from that lagging pose (ADR 0212).
        record.Interpolated = record.IsMoving && record.Node.PhysicsInterpolation && record.Node is not RigidBody3D { HeldKinematic: true };
        SetMember(_moving, record, record.IsMoving);
        SetMember(_areas, record, record.Kind == PhysicsBodyKind.Area);
        var monitor = record.Node is RigidBody3D { ContactMonitor: true };
        SetMember(_monitors, record, monitor);
        var scaled = record.Kind == PhysicsBodyKind.Dynamic && record.Node is RigidBody3D { GravityScale: not 1f and not 0f };
        SetMember(_gravityScaled, record, scaled);
        if ((monitor || record.Kind == PhysicsBodyKind.Area) && record.Overlaps is null)
            record.Overlaps = new(8);
        if (record.Kind == PhysicsBodyKind.Area && record.AreaOverlaps is null)
            record.AreaOverlaps = new(4);
    }

    private static void SetMember(List<BodyRecord3D> list, BodyRecord3D record, bool member)
    {
        var index = list.IndexOf(record);
        if (member && index < 0)
            list.Add(record);
        else if (!member && index >= 0)
            list.RemoveAt(index);
    }

    private static void ApplyKind(BodyRecord3D record)
    {
        var body = record.Body!;
        body.MotionType = record.Kind switch
        {
            PhysicsBodyKind.Static => MotionType.Static,
            PhysicsBodyKind.Dynamic => MotionType.Dynamic,
            _ => MotionType.Kinematic,
        };
    }

    private void ApplyProperties(BodyRecord3D record)
    {
        var body = record.Body!;
        if (record.Node is RigidBody3D rigid && record.Kind == PhysicsBodyKind.Dynamic)
        {
            body.AffectedByGravity = rigid.GravityScale == 1f;
            body.Damping = (StepDamping(rigid.LinearDamp), StepDamping(rigid.AngularDamp));
            body.EnableCcd = rigid.Ccd;
            body.DeactivationTime = rigid.CanSleep ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(1e7);
            body.AllowedMotion = (MotionAxes)((int)MotionAxes.All & ~(int)rigid.AxisLocks);
        }
        else
        {
            body.AffectedByGravity = false;
            body.AllowedMotion = MotionAxes.All; // locks are a dynamic-body feature; kinematic moves must reach their target
        }
    }

    // Godot-style per-second damping → Jitter2's per-step velocity multiplier (1 − d).
    private float StepDamping(float perSecond) => Math.Clamp(1f - MathF.Exp(-perSecond * _delta), 0f, 1f);


    internal static void WakeTouching(RigidBody body)
    {
        foreach (var arbiter in body.Contacts)
        {
            var other = ReferenceEquals(arbiter.Body1, body) ? arbiter.Body2 : arbiter.Body1;
            if (other.MotionType != MotionType.Static)
                other.SetActivationState(true);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Pushing node changes
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Applies pending shape, transform and joint changes; kinematic moves wait for the step unless stepping.</summary>
    private void Flush(bool stepping)
    {
        FlushBodies(stepping);
        FlushJoints(); // after the bodies: their poses and masses are current
    }

    private void FlushBodies(bool stepping)
    {
        for (var i = 0; i < _dirty.Count; i++)
        {
            var record = _dirty[i];
            if (!record.Removed)
            {
                if (record.ShapesDirty)
                    RebuildShapes(record);
                if (record.TransformDirty && (stepping || !WaitsForStep(record)))
                {
                    PushTransform(record);
                }
                else if (record is { TransformDirty: true, MoveWaits: false })
                {
                    record.MoveWaits = true;
                    _waitingMoves.Add(record);
                }
            }

            record.InDirtyList = false;
        }

        _dirty.Clear();
        if (!stepping)
            return;
        foreach (var record in _waitingMoves)
        {
            record.MoveWaits = false;
            if (record is { Removed: false, TransformDirty: true })
                PushTransform(record);
        }

        _waitingMoves.Clear();
    }

    // A kinematic move becomes a velocity at the step.
    private static bool WaitsForStep(BodyRecord3D record) => record.Kind is PhysicsBodyKind.Kinematic or PhysicsBodyKind.Character;

    internal void FlushForQuery() => Flush(stepping: false);

    private void PushTransform(BodyRecord3D record)
    {
        record.TransformDirty = false;
        record.Node.GlobalTransform.Decompose(out var position, out var rotation, out var scale);
        if (!ApproximatelyEqual(scale, record.Scale))
        {
            record.Scale = scale;
            RebuildShapes(record);
        }

        switch (record.Kind)
        {
            case PhysicsBodyKind.Kinematic:
            case PhysicsBodyKind.Character:
                record.HasTarget = true;
                record.TargetPosition = position;
                record.TargetRotation = rotation;
                break;
            default:
                if (CarryWithAncestor(record, position, rotation))
                    break;
                // Static, area: move there. Dynamic: teleport (velocity kept) and restart interpolation.
                if (record.Body is { } body)
                {
                    body.Position = position.ToJ();
                    body.Orientation = rotation.ToJ();
                }

                record.PreviousPosition = record.CurrentPosition = position;
                record.PreviousRotation = record.CurrentRotation = rotation;
                record.RenderAtCurrent = true;
                break;
        }
    }

    // A dynamic body whose node shows an interpolated pose (behind the physics pose) and was moved by an ancestor only:
    // the node's pose is not where the body is, so teleporting the body there would put it back a part of a step every
    // frame (at a whole-step frame, all of it: the body never moves, issue #487). The ancestor's move is applied to the
    // physics pose instead: the body keeps its own motion and is carried. A write to the node itself still teleports.
    private static bool CarryWithAncestor(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        if (record.Kind != PhysicsBodyKind.Dynamic || record.RenderAtCurrent || record.Body is not { } body)
            return false;
        var node = record.Node;
        if (node.Position != record.RenderLocalPosition || node.Rotation != record.RenderLocalRotation)
            return false;
        if (Vector3.DistanceSquared(position, record.RenderPosition) <= 1e-12f && BodyRecord3D.RotationsEqual(rotation, record.RenderRotation))
            return true; // the ancestor was written but did not move: the body is left alone

        var turn = Quaternion.Normalize(rotation * Quaternion.Conjugate(record.RenderRotation));
        record.PreviousPosition = position + Vector3.Transform(record.PreviousPosition - record.RenderPosition, turn);
        record.CurrentPosition = position + Vector3.Transform(record.CurrentPosition - record.RenderPosition, turn);
        record.PreviousRotation = Quaternion.Normalize(turn * record.PreviousRotation);
        record.CurrentRotation = Quaternion.Normalize(turn * record.CurrentRotation);
        record.RenderPosition = position;
        record.RenderRotation = rotation;
        body.Position = record.CurrentPosition.ToJ();
        body.Orientation = record.CurrentRotation.ToJ();
        return true;
    }

    private static bool ApproximatelyEqual(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-10f;

    private void RebuildShapes(BodyRecord3D record)
    {
        record.ShapesDirty = false;
        var body = record.Body;
        if (body is not null && record.Shapes.Count > 0)
        {
            foreach (var shape in record.Shapes)
                _shapeOwners.Remove(shape);
            body.ClearShapes(MassInertiaUpdateMode.Preserve);
        }

        record.Shapes.Clear();
        var node = record.Node;
        var scale = record.Scale;
        var scaleBasis = new Basis(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z);
        for (var i = 0; i < node.ChildCount; i++)
        {
            if (node.GetChild(i) is not CollisionShape3D { Disabled: false, Shape: { } shape } owner)
                continue;
            if (shape.IsConcave && record.Kind == PhysicsBodyKind.Dynamic)
            {
                if (!record.LoggedConcave)
                    Log.Error($"[Physics] '{node.Name}': {shape.GetType().Name} is concave and only works on static or kinematic bodies; ignored.");
                record.LoggedConcave = true;
                continue;
            }

            var local = owner.Transform;
            _shapeScratch.Clear();
            try
            {
                shape.CreateShapes(_shapeScratch, scaleBasis * local.Basis, local.Origin * scale);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // Degenerate data (coplanar hull points, zero scale, ...): the shape is skipped, the body still works.
                Log.Error($"[Physics] '{node.Name}/{owner.Name}': {shape.GetType().Name} is invalid ({e.Message}); ignored.");
                _shapeScratch.Clear();
                continue;
            }

            foreach (var created in _shapeScratch)
            {
                record.Shapes.Add(created);
                if (body is not null)
                {
                    _shapeOwners[created] = owner;
                    body.AddShape(created, MassInertiaUpdateMode.Preserve);
                }
            }
        }

        _shapeScratch.Clear();
        if (body is not null && record.Kind == PhysicsBodyKind.Dynamic && record.Node is RigidBody3D rigid)
        {
            try
            {
                body.SetMassInertia(rigid.Mass);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                Log.Error($"[Physics] '{node.Name}': cannot compute mass properties ({e.Message}); using a unit inertia.");
                body.SetMassInertia(JSymmetricMatrix.Identity, rigid.Mass);
            }
        }

        if (body is not null && record.Kind != PhysicsBodyKind.Static)
            body.SetActivationState(true);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Stepping
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Restores moving bodies from their interpolated render pose to the physics pose.</summary>
    internal void BeforeFixedSteps()
    {
        foreach (var record in _moving)
        {
            if (!record.RenderAtCurrent && !record.TransformDirty)
            {
                record.Node.ApplyPhysicsPose(record.CurrentPosition, record.CurrentRotation, record.Scale);
                record.RenderAtCurrent = true;
            }
        }
    }

    /// <summary>Writes the interpolated pose (previous → current step at <paramref name="alpha"/>) of moving bodies.</summary>
    internal void AfterFixedSteps(float alpha)
    {
        foreach (var record in _moving)
        {
            if (!record.Interpolated)
                continue;
            if (record.TransformDirty)
            {
                // No step ran since an ancestor moved the node: carry the body now, so this frame's pose is interpolated too.
                if (record.Kind != PhysicsBodyKind.Dynamic || record.RenderAtCurrent || record.ShapesDirty)
                    continue;
                record.Node.GlobalTransform.Decompose(out var moved, out var turned, out var scale);
                if (!ApproximatelyEqual(scale, record.Scale) || !CarryWithAncestor(record, moved, turned))
                    continue;
                record.TransformDirty = false;
            }

            if (record.PreviousPosition == record.CurrentPosition && record.PreviousRotation == record.CurrentRotation)
            {
                if (!record.RenderAtCurrent)
                {
                    record.Node.ApplyPhysicsPose(record.CurrentPosition, record.CurrentRotation, record.Scale);
                    record.RenderAtCurrent = true;
                }

                continue;
            }

            var position = Vector3.Lerp(record.PreviousPosition, record.CurrentPosition, alpha);
            var rotation = Quaternion.Slerp(record.PreviousRotation, record.CurrentRotation, alpha);
            record.Node.ApplyPhysicsPose(position, rotation, record.Scale);
            record.RenderAtCurrent = alpha >= 1f;
            record.RenderPosition = position;
            record.RenderRotation = rotation;
            record.RenderLocalPosition = record.Node.Position;
            record.RenderLocalRotation = record.Node.Rotation;
        }
    }

    /// <summary>One fixed step: push node changes, step Jitter2, pull poses, compute contacts/overlaps, dispatch signals.</summary>
    internal void Step(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (delta != _delta)
        {
            _delta = delta;
            foreach (var record in _records)
                if (record.Body is not null)
                    ApplyProperties(record);
        }

        Flush(stepping: true);
        PreStep(delta);
        if (_settings.MultiThreaded)
            JitterPoolWarmUp.Once(); // the pool's locks block for the first time now, not in a later slow frame
        if (MeasureLibraryAllocations)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            _world.Step(delta, _settings.MultiThreaded);
            LibraryAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        else
        {
            _world.Step(delta, _settings.MultiThreaded);
        }

        _step++;
        PostStep();
        CheckJointBreaks(delta);
        ScanContacts();
        ScanAreas();
        Dispatch();
        DispatchJointBreaks();
    }

    private void PreStep(float delta)
    {
        var inverseDelta = 1f / delta;
        foreach (var record in _moving)
        {
            var body = record.Body;
            if (body is null || record.Kind == PhysicsBodyKind.Dynamic)
                continue;

            if (record.HasTarget)
            {
                // Reach the target pose in exactly one step: contacts see a moving body, not a teleport.
                var position = body.Position.ToNumerics();
                var rotation = body.Orientation.ToNumerics();
                var linear = (record.TargetPosition - position) * inverseDelta;
                var angular = AngularVelocityBetween(rotation, record.TargetRotation) * inverseDelta;
                body.Velocity = linear.ToJ();
                body.AngularVelocity = angular.ToJ();
                record.StepVelocity = linear;
                record.StepAngularVelocity = angular;
                record.MovedByTarget = true;
            }
            else if (record.Kind == PhysicsBodyKind.Kinematic)
            {
                body.Velocity = record.KinematicVelocity.ToJ();
                body.AngularVelocity = record.KinematicAngularVelocity.ToJ();
                record.StepVelocity = record.KinematicVelocity;
                record.StepAngularVelocity = record.KinematicAngularVelocity;
                record.MovedByTarget = false;
            }
            else
            {
                body.Velocity = JVector.Zero;
                body.AngularVelocity = JVector.Zero;
            }
        }

        ApplyJointSprings(delta);

        if (_gravityScaled.Count > 0)
        {
            var gravity = _world.Gravity.ToNumerics();
            foreach (var record in _gravityScaled)
            {
                if (record.Body is { IsActive: true } body && record.Node is RigidBody3D rigid)
                    body.AddForce((gravity * (rigid.GravityScale * body.Mass)).ToJ(), wakeup: false);
            }
        }
    }

    /// <summary>The rotation vector (axis × angle) taking <paramref name="from"/> to <paramref name="to"/>.</summary>
    internal static Vector3 AngularVelocityBetween(Quaternion from, Quaternion to)
    {
        var delta = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        if (delta.W < 0)
            delta = Quaternion.Negate(delta); // shortest arc
        var sinHalf = new Vector3(delta.X, delta.Y, delta.Z).Length();
        if (sinHalf < 1e-7f)
            return Vector3.Zero;
        var angle = 2f * MathF.Atan2(sinHalf, delta.W);
        return new Vector3(delta.X, delta.Y, delta.Z) / sinHalf * angle;
    }

    private void PostStep()
    {
        foreach (var record in _moving)
        {
            record.PreviousPosition = record.CurrentPosition;
            record.PreviousRotation = record.CurrentRotation;
            if (record.Kind == PhysicsBodyKind.Character)
            {
                // The node holds the authoritative pose (MoveAndSlide); the Jitter2 body follows it.
                if (record.HasTarget)
                {
                    record.CurrentPosition = record.TargetPosition;
                    record.CurrentRotation = record.TargetRotation;
                }

                record.HasTarget = false;
                continue;
            }

            record.HasTarget = false;
            var body = record.Body!;
            var position = body.Position.ToNumerics();
            var rotation = body.Orientation.ToNumerics();
            record.CurrentPosition = position;
            record.CurrentRotation = rotation;
            if (record.PreviousPosition != position || record.PreviousRotation != rotation || !record.RenderAtCurrent)
            {
                record.Node.ApplyPhysicsPose(position, rotation, record.Scale);
                record.RenderAtCurrent = true;
            }

            if (record.Kind == PhysicsBodyKind.Dynamic)
            {
                var sleeping = !body.IsActive;
                if (sleeping != record.WasSleeping)
                {
                    record.WasSleeping = sleeping;
                    _events.Add(new PhysicsEvent<BodyRecord3D>(PhysicsEventKind.SleepChanged, record, null, record.Sequence, 0));
                }
            }
        }
    }

    private void ScanContacts()
    {
        foreach (var monitor in _monitors)
        {
            if (monitor.Body is not { } body || monitor.Overlaps is not { } touching)
                continue;
            foreach (var arbiter in body.Contacts)
            {
                var other = ReferenceEquals(arbiter.Body1, body) ? arbiter.Body2 : arbiter.Body1;
                if (other.Tag is not BodyRecord3D otherRecord || otherRecord.Removed)
                    continue;
                ref var data = ref arbiter.Handle.Data;
                if ((data.UsageMask & ContactData.MaskContactAll) == 0)
                    continue; // all contact points broken this step
                Touch(monitor, touching, otherRecord, PhysicsEventKind.ContactEntered);
            }

            Untouch(monitor, touching, PhysicsEventKind.ContactExited);
        }
    }

    private void ScanAreas()
    {
        // Bounds first: every monitoring area tests the others' (areas have no Jitter2 body, so no broadphase entry).
        foreach (var area in _areas)
        {
            var position = area.CurrentPosition.ToJ();
            var rotation = area.CurrentRotation.ToJ();
            for (var i = 0; i < area.Shapes.Count; i++)
            {
                area.Shapes[i].CalculateBoundingBox(rotation, position, out var shapeBox);
                area.AreaBounds = i == 0 ? shapeBox : JBoundingBox.CreateMerged(area.AreaBounds, shapeBox);
            }
        }

        foreach (var area in _areas)
        {
            if (area.Overlaps is not { } overlaps || area.AreaOverlaps is not { } areaOverlaps)
                continue;
            if (area.Node is Area3D { Monitoring: false } || area.Shapes.Count == 0)
            {
                Untouch(area, overlaps, PhysicsEventKind.AreaExited, everything: true);
                Untouch(area, areaOverlaps, PhysicsEventKind.AreaAreaExited, everything: true);
                continue;
            }

            var position = area.CurrentPosition.ToJ();
            var rotation = area.CurrentRotation.ToJ();
            _proxies.Clear();
            var sink = new ProxySink(_proxies);
            _world.DynamicTree.Query(ref sink, area.AreaBounds);
            foreach (var proxy in _proxies)
            {
                if (proxy is not RigidBodyShape { RigidBody: { } otherBody } otherShape ||
                    otherBody.Tag is not BodyRecord3D other || other.Removed || (area.Mask & other.Layer) == 0)
                    continue;
                if (overlaps.TryGetValue(other, out var seen) && seen == _step)
                    continue;
                var otherPosition = otherBody.Position;
                var otherRotation = otherBody.Orientation;
                foreach (var areaShape in area.Shapes)
                {
                    if (NarrowPhase.Overlap(areaShape, otherShape, rotation, otherRotation, position, otherPosition))
                    {
                        Touch(area, overlaps, other, PhysicsEventKind.AreaEntered);
                        break;
                    }
                }
            }

            _proxies.Clear();
            Untouch(area, overlaps, PhysicsEventKind.AreaExited);
            ScanOtherAreas(area, areaOverlaps, position, rotation);
            Untouch(area, areaOverlaps, PhysicsEventKind.AreaAreaExited);
        }
    }

    // A pairwise pass over the space's areas: fine for the dozens a scene has (bounds reject most pairs cheaply).
    private void ScanOtherAreas(BodyRecord3D area, Dictionary<BodyRecord3D, long> overlaps, JVector position, JQuaternion rotation)
    {
        foreach (var other in _areas)
        {
            if (ReferenceEquals(other, area) || other.Shapes.Count == 0 || other.Node is not Area3D { Monitorable: true } ||
                (area.Mask & other.Layer) == 0 || Disjoint(area.AreaBounds, other.AreaBounds))
                continue;
            if (ShapesOverlap(area.Shapes, other.Shapes, rotation, other.CurrentRotation.ToJ(), position, other.CurrentPosition.ToJ()))
                Touch(area, overlaps, other, PhysicsEventKind.AreaAreaEntered);
        }
    }

    private static bool ShapesOverlap(List<RigidBodyShape> a, List<RigidBodyShape> b, JQuaternion rotationA, JQuaternion rotationB,
        JVector positionA, JVector positionB)
    {
        foreach (var shapeA in a)
            foreach (var shapeB in b)
                if (NarrowPhase.Overlap(shapeA, shapeB, rotationA, rotationB, positionA, positionB))
                    return true;
        return false;
    }

    private static bool Disjoint(in JBoundingBox a, in JBoundingBox b) =>
        a.Max.X < b.Min.X || b.Max.X < a.Min.X || a.Max.Y < b.Min.Y || b.Max.Y < a.Min.Y || a.Max.Z < b.Min.Z || b.Max.Z < a.Min.Z;

    private void Touch(BodyRecord3D receiver, Dictionary<BodyRecord3D, long> set, BodyRecord3D other, PhysicsEventKind entered)
    {
        if (set.TryAdd(other, _step))
            _events.Add(new PhysicsEvent<BodyRecord3D>(entered, receiver, other, receiver.Sequence, other.Sequence));
        else
            set[other] = _step;
    }

    private void Untouch(BodyRecord3D receiver, Dictionary<BodyRecord3D, long> set, PhysicsEventKind exited, bool everything = false)
    {
        if (set.Count == 0)
            return;
        foreach (var (other, seen) in set)
        {
            if (!everything && seen == _step)
                continue;
            set.Remove(other); // allowed while enumerating
            _events.Add(new PhysicsEvent<BodyRecord3D>(exited, receiver, other, receiver.Sequence, other.Sequence));
        }
    }

    private void Dispatch()
    {
        if (_events.Count == 0)
            return;
        _events.Sort(PhysicsEvent<BodyRecord3D>.Comparer.Instance);
        (_dispatching, _events) = (_events, _dispatching);
        try
        {
            // Index loop: handlers may free nodes (records are flagged Removed and skipped) or add new ones.
            for (_dispatchIndex = 0; _dispatchIndex < _dispatching.Count; _dispatchIndex++)
            {
                var e = _dispatching[_dispatchIndex];
                if (e.Receiver.Removed)
                    continue;
                // An enter is stale once its pair is gone (other body freed, monitor or area turned off). An exit is
                // still delivered when the other body was freed after it was queued (no other exit is emitted then).
                if (e.Kind is PhysicsEventKind.ContactEntered or PhysicsEventKind.AreaEntered or PhysicsEventKind.AreaAreaEntered &&
                    (e.Other!.Removed ||
                     (e.Kind == PhysicsEventKind.AreaAreaEntered ? e.Receiver.AreaOverlaps : e.Receiver.Overlaps) is not { } current ||
                     !current.ContainsKey(e.Other)))
                    continue;
                switch (e.Kind)
                {
                    case PhysicsEventKind.ContactEntered:
                    case PhysicsEventKind.AreaEntered:
                        e.Receiver.Node.EmitBodyEntered(e.Other!.Node);
                        break;
                    case PhysicsEventKind.ContactExited:
                    case PhysicsEventKind.AreaExited:
                        e.Receiver.Node.EmitBodyExited(e.Other!.Node);
                        break;
                    case PhysicsEventKind.AreaAreaEntered:
                        ((Area3D)e.Receiver.Node).EmitAreaEntered((Area3D)e.Other!.Node);
                        break;
                    case PhysicsEventKind.AreaAreaExited:
                        ((Area3D)e.Receiver.Node).EmitAreaExited((Area3D)e.Other!.Node);
                        break;
                    case PhysicsEventKind.SleepChanged:
                        e.Receiver.Node.EmitSleepingStateChanged();
                        break;
                }
            }
        }
        finally
        {
            _dispatching.Clear();
            _dispatchIndex = -1;
        }
    }


    internal CollisionShape3D? FindShapeOwner(IDynamicTreeProxy proxy) =>
        proxy is RigidBodyShape shape && _shapeOwners.TryGetValue(shape, out var owner) ? owner : null;

    // ------------------------------------------------------------------------------------------------------------
    // Character queries
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sweeps every shape of <paramref name="record"/> from the given pose along <paramref name="motion"/>; the closest
    /// hit wins. Jitter2's sweep reports contacts within a few millimetres as "already touching" (fraction 0, no
    /// normal); the normal then comes from a distance (or penetration) query against the hit shape.
    /// </summary>
    internal bool CastBody(BodyRecord3D record, Vector3 position, Quaternion rotation, Vector3 motion, out BodyCastHit3D hit)
    {
        hit = default;
        if (record.Body is not { } self || motion.LengthSquared() < 1e-14f)
            return false;
        FlushForQuery();
        using var mute = new JitterLogMute();
        _filters.Begin(record.Mask, self);
        var best = float.MaxValue;
        var positionJ = position.ToJ();
        var rotationJ = rotation.ToJ();
        var motionJ = motion.ToJ();
        try
        {
            foreach (var shape in record.Shapes)
            {
                if (!_world.DynamicTree.SweepCast(shape, rotationJ, positionJ, motionJ, 1f, _filters.SweepPre, null,
                        out var proxy, out _, out var pointB, out var normal, out var lambda) || lambda >= best)
                    continue;
                if (proxy is not RigidBodyShape { RigidBody: { Tag: BodyRecord3D other } otherBody } otherShape)
                    continue;
                best = lambda;
                hit.Fraction = lambda;
                hit.Point = pointB.ToNumerics();
                hit.Collider = other.Node;
                // Jitter2's sweep normal points from the swept shape towards the hit one; surfaces face the other way.
                var surface = -normal.ToNumerics();
                if (surface.LengthSquared() < 1e-12f &&
                    !ContactNormal(shape, otherShape, otherBody, rotationJ, positionJ, out surface, out hit.Point))
                    surface = Vector3.Zero;
                hit.Normal = surface == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(surface);
            }
        }
        finally
        {
            _filters.End();
        }

        return best <= 1f;
    }

    /// <summary>The surface normal of <paramref name="other"/> facing <paramref name="shape"/> when they touch or overlap.</summary>
    private static bool ContactNormal(RigidBodyShape shape, RigidBodyShape other, RigidBody otherBody, in JQuaternion rotation,
        in JVector position, out Vector3 normal, out Vector3 point)
    {
        if (NarrowPhase.Distance(shape, other, rotation, otherBody.Orientation, position, otherBody.Position,
                out _, out var pointB, out var n, out _) ||
            NarrowPhase.MprEpa(shape, other, rotation, otherBody.Orientation, position, otherBody.Position,
                out _, out pointB, out n, out _))
        {
            normal = -n.ToNumerics(); // both report the direction from the shape towards the other one
            point = pointB.ToNumerics();
            return normal.LengthSquared() > 1e-12f;
        }

        normal = default;
        point = default;
        return false;
    }

    /// <summary>
    /// Recovery: pushes <paramref name="position"/> out of everything the body's shapes penetrate or come closer to than
    /// <paramref name="margin"/>, leaving <paramref name="margin"/> clearance. Everything within the margin counts as a
    /// contact (that is how a resting character stays "on the floor"). Returns how many contacts were found (written to
    /// <paramref name="contacts"/>, up to its length).
    /// </summary>
    internal int RecoverBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, Span<CharacterContact3D> contacts,
        out bool pushed)
    {
        using var mute = new JitterLogMute();
        pushed = false;
        if (record.Body is not { } self)
            return 0;
        FlushForQuery();
        if (record.Shapes.Count == 0)
            return 0;
        var rotationJ = rotation.ToJ();
        var box = JBoundingBox.SmallBox;
        for (var i = 0; i < record.Shapes.Count; i++)
        {
            record.Shapes[i].CalculateBoundingBox(rotationJ, position.ToJ(), out var shapeBox);
            box = i == 0 ? shapeBox : JBoundingBox.CreateMerged(box, shapeBox);
        }

        box.Min -= new JVector(margin * 2);
        box.Max += new JVector(margin * 2);
        _proxies.Clear();
        var sink = new ProxySink(_proxies);
        _world.DynamicTree.Query(ref sink, box);
        var found = 0;
        foreach (var proxy in _proxies)
        {
            if (proxy is not RigidBodyShape { RigidBody: { } otherBody } otherShape || ReferenceEquals(otherBody, self) ||
                otherBody.Tag is not BodyRecord3D other || other.Removed || (record.Mask & other.Layer) == 0)
                continue;
            foreach (var shape in record.Shapes)
            {
                // Both queries report the normal from the body towards the other shape: back out along its negative.
                JVector normal, pointB;
                float push;
                // EPA first (ADR 0128): one signed distance for touching, separated and overlapping shapes, accurate to
                // well under a millimetre on large shapes where GJK and MPR answer near contact are off by millimetres.
                if (NarrowPhase.Collision(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out pointB, out normal, out var epaDepth))
                {
                    if (epaDepth <= -margin * 2)
                        continue;
                    push = MathF.Max(0f, epaDepth + margin);
                }
                else if (NarrowPhase.Distance(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out pointB, out normal, out var distance))
                {
                    // Within two margins counts as touching (a resting or slope-walking body hovers at about one
                    // margin); only closer than one margin is pushed back out.
                    if (distance >= margin * 2)
                        continue;
                    push = MathF.Max(0f, margin - distance);
                }
                else if (NarrowPhase.MprEpa(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                             out _, out pointB, out normal, out var penetration) && penetration >= 0)
                {
                    push = penetration + margin;
                }
                else
                {
                    continue;
                }

                var direction = -normal.ToNumerics();
                if (direction.LengthSquared() < 1e-12f)
                    continue;
                direction = Vector3.Normalize(direction);
                position += direction * push;
                pushed |= push > 0;
                if (found < contacts.Length)
                    contacts[found++] = new CharacterContact3D { Normal = direction, Point = pointB.ToNumerics(), Collider = other.Node };
            }
        }

        _proxies.Clear();
        return found;
    }

    /// <summary>
    /// Moves a character body that a cast left a little short of <paramref name="collider"/> onto the safe margin
    /// (ADR 0128): Jitter2's sweep reports hits up to a few millimetres early on large shapes, which left bodies resting
    /// above the band recovery treats as touching. Uses EPA's exact signed distance along its normal; gaps larger than
    /// <paramref name="maxGap"/> beyond the margin are left alone. Returns true if the body moved.
    /// </summary>
    internal bool SettleBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, CollisionObject3D collider, float maxGap)
    {
        if (record.Body is null || collider.Record is not { Body: { } otherBody } other || other.Removed)
            return false;
        FlushForQuery();
        using var mute = new JitterLogMute();
        var rotationJ = rotation.ToJ();
        var best = float.MaxValue;
        var bestNormal = JVector.Zero;
        foreach (var shape in record.Shapes)
            foreach (var otherShape in other.Shapes)
                if (NarrowPhase.Collision(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out _, out var normal, out var depth) && -depth < best)
                {
                    best = -depth; // separation
                    bestNormal = normal;
                }

        if (best <= margin || best > margin + maxGap)
            return false;
        var direction = bestNormal.ToNumerics();
        if (direction.LengthSquared() < 1e-12f)
            return false;
        position += Vector3.Normalize(direction) * (best - margin); // the normal points from the body towards the other shape
        return true;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Debug draw
    // ------------------------------------------------------------------------------------------------------------

    private static readonly Vector4 StaticColor = new(0.35f, 0.85f, 0.35f, 1f);
    private static readonly Vector4 DynamicColor = new(1f, 0.6f, 0.2f, 1f);
    private static readonly Vector4 SleepingColor = new(0.55f, 0.55f, 0.6f, 1f);
    private static readonly Vector4 KinematicColor = new(0.35f, 0.65f, 1f, 1f);
    private static readonly Vector4 AreaColor = new(0.2f, 0.9f, 0.9f, 0.7f);

    /// <summary>Adds the wireframe of every collision shape (at the nodes' current, interpolated pose) to <paramref name="lines"/>.</summary>
    internal void DrawDebug(DebugLines lines, bool shapes = true)
    {
        if (!shapes)
        {
            DrawJointsDebug(lines);
            return;
        }

        foreach (var record in _records)
        {
            var color = record.Kind switch
            {
                PhysicsBodyKind.Static => StaticColor,
                PhysicsBodyKind.Dynamic => record.Body is { IsActive: false } ? SleepingColor : DynamicColor,
                PhysicsBodyKind.Area => AreaColor,
                _ => KinematicColor,
            };
            var node = record.Node;
            for (var i = 0; i < node.ChildCount; i++)
                if (node.GetChild(i) is CollisionShape3D { Disabled: false, Shape: { } shape } owner && owner.IsVisibleInTree())
                    shape.DrawDebug(lines, owner.GlobalTransform, color);
        }

        DrawJointsDebug(lines);
    }

    /// <summary>Destroys the Jitter2 world; the space's objects are detached from it.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var record in _records)
        {
            record.Removed = true;
            record.Node.Record = null;
            record.Body = null;
        }

        foreach (var joint in _joints)
        {
            joint.Removed = true;
            joint.ForgetConstraints();
            joint.Node.Record = null;
        }

        _records.Clear();
        _moving.Clear();
        _areas.Clear();
        _monitors.Clear();
        _gravityScaled.Clear();
        _dirty.Clear();
        _waitingMoves.Clear();
        _shapeOwners.Clear();
        _joints.Clear();
        _dirtyJoints.Clear();
        _brokenJoints.Clear();
        _breakable.Clear();
        _sprung.Clear();
        if (ReferenceEquals(World3D.PhysicsSpace, this))
            World3D.PhysicsSpace = null;
        _world.Dispose();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Filters
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Collision layers on Jitter2's broad phase (Godot OR semantics). Runs on worker threads: it only reads record
    /// fields, which change on the main thread between steps.
    /// </summary>
    private sealed class LayerFilter : IBroadPhaseFilter
    {
        public bool Filter(IDynamicTreeProxy proxyA, IDynamicTreeProxy proxyB)
        {
            if (proxyA is not RigidBodyShape { RigidBody.Tag: BodyRecord3D a } || proxyB is not RigidBodyShape { RigidBody.Tag: BodyRecord3D b })
                return true;
            if ((a.Layer & b.Mask) == 0 && (b.Layer & a.Mask) == 0)
                return false;
            if (a.Group != 0 && a.Group == b.Group)
                return false;
            if (a.Excluded is { } excluded)
                foreach (var other in excluded)
                    if (ReferenceEquals(other, b))
                        return false;
            return true;
        }
    }

    /// <summary>Cached query filter delegates over mutable state (no per-query allocation).</summary>
    internal sealed class QueryFilters
    {
        private uint _mask;
        private RigidBody? _exclude;

        public QueryFilters()
        {
            RayPre = Accept;
            SweepPre = Accept;
            RayPostOutside = static result => result.Normal != JVector.Zero;
        }

        public DynamicTree.RayCastFilterPre RayPre { get; }

        /// <summary>Rejects shapes that contain the ray's origin (Jitter2 reports them with a zero normal).</summary>
        public DynamicTree.RayCastFilterPost RayPostOutside { get; }
        public DynamicTree.SweepCastFilterPre SweepPre { get; }

        public void Begin(uint mask, RigidBody? exclude)
        {
            _mask = mask;
            _exclude = exclude;
        }

        public void End() => _exclude = null;

        public bool Accept(IDynamicTreeProxy proxy) =>
            proxy is RigidBodyShape { RigidBody: { } body } && !ReferenceEquals(body, _exclude) &&
            body.Tag is BodyRecord3D { Removed: false } record && (record.Layer & _mask) != 0;
    }

    internal QueryFilters Filters => _filters;

    internal List<IDynamicTreeProxy> ProxyScratch => _proxies;

    /// <summary>Collects tree query results into a reused list.</summary>
    internal readonly struct ProxySink(List<IDynamicTreeProxy> list) : ISink<IDynamicTreeProxy>
    {
        public void Add(in IDynamicTreeProxy item) => list.Add(item);
    }
}

/// <summary>
/// Detaches Jitter2's log listener for the scope of a character query (cast, recovery, settle). Jitter2 formats a warning
/// string for every EPA that does not converge (<c>string.Format</c>, only while a listener is set); character queries
/// expect that on dense terrain (ADR 0128: the next query takes over), so warning about it would allocate on the main
/// thread every few seconds of walking and break the 0 B frame. Queries run on the main thread outside the world step.
/// </summary>
internal readonly ref struct JitterLogMute
{
    private readonly Action<Jitter2.Logger.LogLevel, string>? _listener;

    public JitterLogMute()
    {
        _listener = Jitter2.Logger.Listener;
        Jitter2.Logger.Listener = null;
    }

    public void Dispose() => Jitter2.Logger.Listener = _listener;
}
