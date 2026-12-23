using System.Buffers;
using System.Numerics;
using Jitter2.Collision.Shapes;
using Jitter2.Dynamics;

namespace MainframeEngine;

/// <summary>The physics state of one collision object in a <see cref="PhysicsSpace3D"/>.</summary>
internal sealed class BodyRecord3D(CollisionObject3D node, PhysicsSpace3D space, long sequence)
{
    public readonly CollisionObject3D Node = node;
    public readonly PhysicsSpace3D Space = space;
    public readonly long Sequence = sequence;
    public PhysicsBodyKind Kind;

    /// <summary>The backend holds a body for this record (areas have none, and neither has a removed object).</summary>
    public bool HasBody;

    /// <summary>What <see cref="JitterBackend3D"/> keeps for the record: its body (null: an area) and its shapes.</summary>
    public RigidBody? JitterBody;
    public readonly List<RigidBodyShape> JitterShapes = [];

    /// <summary>What <see cref="JoltBackend3D"/> keeps for the record.</summary>
    public JoltBody3D? Jolt;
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

    /// <summary>Shapes the backend made from the node's <see cref="CollisionShape3D"/> children (a terrain counts its pieces).</summary>
    public int ShapeCount;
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

    /// <summary>The scan that found this body last: an area scan reports each body once (<see cref="PhysicsBackend3D.CollectBodiesInArea"/>).</summary>
    public long ScanStamp;

    /// <summary>Joints created on this body (ADR 0211); removing the body destroys them and they wait for it to return.</summary>
    public List<JointRecord3D>? Joints;

    /// <summary>
    /// Bodies this one must not collide with (joints with <c>ExcludeNodesFromCollision</c>). Replaced, never mutated, on
    /// the main thread between steps: the backend's collision filter reads it on its worker threads.
    /// </summary>
    public BodyRecord3D[]? Excluded;

    public bool IsMoving => Kind is PhysicsBodyKind.Dynamic or PhysicsBodyKind.Kinematic or PhysicsBodyKind.Character;

    private PhysicsBackend3D Backend => Space.Backend;

    // ---- state the nodes read and write --------------------------------------------------------------------------

    public Vector3 GetLinearVelocity() => Kind switch
    {
        PhysicsBodyKind.Dynamic => Backend.GetLinearVelocity(this),
        PhysicsBodyKind.Kinematic => MovedByTarget ? StepVelocity : KinematicVelocity,
        _ => Vector3.Zero,
    };

    /// <summary>The simulated body's velocities: for a kinematic body moved by its node, what reached the last target.</summary>
    public void GetBodyVelocity(out Vector3 linear, out Vector3 angular)
    {
        linear = HasBody ? Backend.GetLinearVelocity(this) : Vector3.Zero;
        angular = HasBody ? Backend.GetAngularVelocity(this) : Vector3.Zero;
    }

    public Vector3 GetAngularVelocity() => Kind switch
    {
        PhysicsBodyKind.Dynamic => Backend.GetAngularVelocity(this),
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
                linear = Backend.GetLinearVelocity(this);
                angular = Backend.GetAngularVelocity(this);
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
            Backend.SetLinearVelocity(this, velocity);
        else if (Kind == PhysicsBodyKind.Kinematic)
        {
            KinematicVelocity = velocity;
            MovedByTarget = false;
        }
    }

    public void SetAngularVelocity(Vector3 velocity)
    {
        if (Kind == PhysicsBodyKind.Dynamic)
            Backend.SetAngularVelocity(this, velocity);
        else if (Kind == PhysicsBodyKind.Kinematic)
        {
            KinematicAngularVelocity = velocity;
            MovedByTarget = false;
        }
    }

    public bool IsSleeping => Kind == PhysicsBodyKind.Dynamic && HasBody && !Backend.IsAwake(this);

    public void ApplyForce(Vector3 force, Vector3? position)
    {
        if (Kind == PhysicsBodyKind.Dynamic && HasBody)
            Backend.AddForce(this, force, position);
    }

    public void ApplyImpulse(Vector3 impulse, Vector3? position)
    {
        if (Kind == PhysicsBodyKind.Dynamic && HasBody)
            Backend.AddImpulse(this, impulse, position);
    }

    public void ApplyTorque(Vector3 torque)
    {
        if (Kind == PhysicsBodyKind.Dynamic && HasBody)
            Backend.AddTorque(this, torque);
    }

    /// <summary>Moves the body (and node) to a pose now and restarts interpolation from it.</summary>
    public void Teleport(Vector3 position, Quaternion rotation)
    {
        rotation = Quaternion.Normalize(rotation);
        Node.ApplyPhysicsPose(position, rotation, Scale);
        if (HasBody)
        {
            Backend.SetPose(this, position, rotation);
            if (Kind != PhysicsBodyKind.Static)
                Backend.Wake(this);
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
        if (HasBody)
            Backend.OnFilterChanged(this);
    }

    /// <summary>The node's physics material (or its values) changed.</summary>
    public void ApplyMaterial()
    {
        if (!HasBody)
            return;
        var material = Node switch
        {
            RigidBody3D rigid => rigid.PhysicsMaterial,
            StaticBody3D stat => stat.PhysicsMaterial,
            _ => null,
        };
        Backend.SetMaterial(this, material?.Friction ?? PhysicsMaterial.DefaultFriction, material?.Bounce ?? 0f);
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
/// The physics side of a <see cref="World3D"/>, owned by the <see cref="PhysicsServer3D"/>. Holds the bodies of the
/// collision objects in that world, steps them, writes poses back to the nodes, interpolates them for rendering and
/// queues contact/area/sleep signals, dispatched on the main thread after each step. The simulation itself (bodies,
/// shapes, contacts, queries) is behind <see cref="PhysicsBackend3D"/>.
/// </summary>
/// <remarks>Not thread-safe: nodes and queries use it from the main thread; the backend may use worker threads inside a step.</remarks>
public sealed partial class PhysicsSpace3D : IDisposable
{
    private readonly PhysicsBackend3D _backend;
    private readonly List<BodyRecord3D> _records = [];
    private readonly List<BodyRecord3D> _dirty = [];
    private readonly List<BodyRecord3D> _waitingMoves = []; // kinematic moves: a query does not go through them again
    private readonly List<BodyRecord3D> _moving = [];
    private readonly List<BodyRecord3D> _areas = [];
    private readonly List<BodyRecord3D> _monitors = [];
    private readonly List<BodyRecord3D> _gravityScaled = [];
    private List<PhysicsEvent<BodyRecord3D>> _events = [];
    private List<PhysicsEvent<BodyRecord3D>> _dispatching = [];
    private readonly List<BodyRecord3D> _found = [];
    private int _dispatchIndex = -1;
    private long _sequence;
    private long _step;
    private float _delta = 1f / 60f;
    private bool _disposed;

    internal PhysicsSpace3D(SceneViewport viewport, PhysicsSettings3D settings)
    {
        _substeps = Math.Max(1, settings.SubstepCount);
        Viewport = viewport;
        _backend = settings.UsesJolt ? new JoltBackend3D(settings) : new JitterBackend3D(settings);
        World3D.PhysicsSpace = this;
    }

    /// <summary>The viewport whose world this space simulates (debug lines go to its batch).</summary>
    public SceneViewport Viewport { get; }

    public World3D World3D => Viewport.World3D;

    /// <summary>Collision objects in the space.</summary>
    public int ObjectCount => _records.Count;

    /// <summary>Bodies currently awake (simulated).</summary>
    public int ActiveBodyCount => _backend.ActiveBodyCount;

    /// <summary>Physics steps run so far.</summary>
    public long StepCount => _step;

    /// <summary>Gravity in m/s².</summary>
    public Vector3 Gravity
    {
        get => _backend.Gravity;
        set => _backend.Gravity = value;
    }

    /// <summary>Queries against this space (also <see cref="World3D.DirectSpaceState"/>).</summary>
    public PhysicsDirectSpaceState3D DirectSpaceState => World3D.DirectSpaceState;

    internal PhysicsBackend3D Backend => _backend;

    /// <summary>
    /// Test hook: when set, bytes allocated on this thread inside the backend's step (Jitter2's own; its worker pool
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
            _backend.CreateBody(record, position, rotation);
            record.HasBody = true;
            _backend.SetProperties(record, _delta);
            record.ApplyMaterial();
            if (node is RigidBody3D rigid && record.Kind == PhysicsBodyKind.Dynamic)
            {
                if (rigid.InitialLinearVelocity != Vector3.Zero)
                    _backend.SetLinearVelocity(record, rigid.InitialLinearVelocity);
                if (rigid.InitialAngularVelocity != Vector3.Zero)
                    _backend.SetAngularVelocity(record, rigid.InitialAngularVelocity);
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
        _backend.Remove(record);
        record.HasBody = false;
        record.ShapeCount = 0;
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
        if (record.Kind == PhysicsBodyKind.Dynamic)
            return; // no triangle meshes, the only shapes that take long
        var node = record.Node;
        for (var i = 0; i < node.ChildCount; i++)
            if (node.GetChild(i) is CollisionShape3D { Disabled: false, Shape: { IsConcave: true } shape } owner)
                _backend.BuildAhead(shape, PlaceOf(record, owner));
    }

    // Rotation and scale of a shape in its body.
    private static Basis PlaceOf(BodyRecord3D record, CollisionShape3D owner)
    {
        var scale = record.Scale;
        return new Basis(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z) * owner.Transform.Basis;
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
        if (record.HasBody)
        {
            _backend.SetKind(record);
            _backend.SetProperties(record, _delta);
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
        if (record.HasBody)
            _backend.SetProperties(record, _delta);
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
        if (record.HasBody)
            _backend.OnContactMonitorChanged(record, _delta);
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

    /// <summary>Hands on what nodes changed. Without changes it only reads, so queries on several threads may call it.</summary>
    internal void FlushForQuery()
    {
        if (_dirty.Count > 0 || _dirtyJoints.Count > 0 || _retryPendingJoints)
            Flush(stepping: false);
    }

    /// <summary>Whether rays may be cast on several threads at once, between steps and after <see cref="FlushForQuery"/>.</summary>
    internal bool ConcurrentQueries => _backend.ConcurrentQueries;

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
                if (record.HasBody)
                    _backend.SetPose(record, position, rotation);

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
    private bool CarryWithAncestor(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        if (record.Kind != PhysicsBodyKind.Dynamic || record.RenderAtCurrent || !record.HasBody)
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
        _backend.SetPose(record, record.CurrentPosition, record.CurrentRotation);
        return true;
    }

    private static bool ApproximatelyEqual(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-10f;

    private void RebuildShapes(BodyRecord3D record)
    {
        record.ShapesDirty = false;
        _backend.ClearShapes(record);
        record.ShapeCount = 0;
        var node = record.Node;
        var scale = record.Scale;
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

            try
            {
                record.ShapeCount += _backend.AddShape(record, owner, shape, PlaceOf(record, owner), owner.Transform.Origin * scale);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // Degenerate data (coplanar hull points, zero scale, ...): the shape is skipped, the body still works.
                Log.Error($"[Physics] '{node.Name}/{owner.Name}': {shape.GetType().Name} is invalid ({e.Message}); ignored.");
            }
        }

        _backend.OnShapesAdded(record);
        if (!record.HasBody)
            return;
        if (record.Kind == PhysicsBodyKind.Dynamic && node is RigidBody3D rigid)
        {
            try
            {
                _backend.SetMass(record, rigid.Mass);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                Log.Error($"[Physics] '{node.Name}': cannot compute mass properties ({e.Message}); using a unit inertia.");
                _backend.SetUnitInertia(record, rigid.Mass);
            }
        }

        if (record.Kind != PhysicsBodyKind.Static)
            _backend.Wake(record);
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

    /// <summary>One fixed step: push node changes, step the backend, pull poses, compute contacts/overlaps, dispatch signals.</summary>
    internal void Step(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (delta != _delta)
        {
            _delta = delta;
            foreach (var record in _records)
                if (record.HasBody)
                    _backend.SetProperties(record, delta);
        }

        Flush(stepping: true);
        PreStep(delta);
        if (MeasureLibraryAllocations)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            _backend.Step(delta);
            LibraryAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        else
        {
            _backend.Step(delta);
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
            if (!record.HasBody || record.Kind == PhysicsBodyKind.Dynamic)
                continue;

            if (record.HasTarget)
            {
                // Reach the target pose in exactly one step: contacts see a moving body, not a teleport.
                _backend.GetPose(record, out var position, out var rotation);
                record.StepVelocity = (record.TargetPosition - position) * inverseDelta;
                record.StepAngularVelocity = AngularVelocityBetween(rotation, record.TargetRotation) * inverseDelta;
                record.MovedByTarget = true;
                _backend.SetVelocity(record, record.StepVelocity, record.StepAngularVelocity);
            }
            else if (record.Kind == PhysicsBodyKind.Kinematic)
            {
                record.StepVelocity = record.KinematicVelocity;
                record.StepAngularVelocity = record.KinematicAngularVelocity;
                record.MovedByTarget = false;
                _backend.SetVelocity(record, record.StepVelocity, record.StepAngularVelocity);
            }
            else
            {
                _backend.SetVelocity(record, Vector3.Zero, Vector3.Zero);
            }
        }

        _backend.BeforeStep(delta);
        if (_gravityScaled.Count > 0)
            _backend.AddScaledGravity(_gravityScaled);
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
                // The node holds the authoritative pose (MoveAndSlide); the simulated body follows it.
                if (record.HasTarget)
                {
                    record.CurrentPosition = record.TargetPosition;
                    record.CurrentRotation = record.TargetRotation;
                }

                record.HasTarget = false;
                continue;
            }

            record.HasTarget = false;
            _backend.GetPose(record, out var position, out var rotation);
            record.CurrentPosition = position;
            record.CurrentRotation = rotation;
            if (record.PreviousPosition != position || record.PreviousRotation != rotation || !record.RenderAtCurrent)
            {
                record.Node.ApplyPhysicsPose(position, rotation, record.Scale);
                record.RenderAtCurrent = true;
            }

            if (record.Kind == PhysicsBodyKind.Dynamic)
            {
                var sleeping = !_backend.IsAwake(record);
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
            if (!monitor.HasBody || monitor.Overlaps is not { } touching)
                continue;
            _found.Clear();
            _backend.CollectTouching(monitor, _found);
            foreach (var other in _found)
                Touch(monitor, touching, other, PhysicsEventKind.ContactEntered);
            Untouch(monitor, touching, PhysicsEventKind.ContactExited);
        }

        _found.Clear();
    }

    private void ScanAreas()
    {
        if (_areas.Count == 0)
            return;
        _backend.BeginAreaScan(_areas);
        foreach (var area in _areas)
        {
            if (area.Overlaps is not { } overlaps || area.AreaOverlaps is not { } areaOverlaps)
                continue;
            if (area.Node is Area3D { Monitoring: false } || area.ShapeCount == 0)
            {
                Untouch(area, overlaps, PhysicsEventKind.AreaExited, everything: true);
                Untouch(area, areaOverlaps, PhysicsEventKind.AreaAreaExited, everything: true);
                continue;
            }

            _found.Clear();
            _backend.CollectBodiesInArea(area, _found);
            foreach (var other in _found)
                Touch(area, overlaps, other, PhysicsEventKind.AreaEntered);
            Untouch(area, overlaps, PhysicsEventKind.AreaExited);
            ScanOtherAreas(area, areaOverlaps);
            Untouch(area, areaOverlaps, PhysicsEventKind.AreaAreaExited);
        }

        _found.Clear();
    }

    // A pairwise pass over the space's areas: fine for the dozens a scene has (bounds reject most pairs cheaply).
    private void ScanOtherAreas(BodyRecord3D area, Dictionary<BodyRecord3D, long> overlaps)
    {
        foreach (var other in _areas)
        {
            if (ReferenceEquals(other, area) || other.ShapeCount == 0 || other.Node is not Area3D { Monitorable: true } ||
                (area.Mask & other.Layer) == 0)
                continue;
            if (_backend.AreasOverlap(area, other))
                Touch(area, overlaps, other, PhysicsEventKind.AreaAreaEntered);
        }
    }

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


    // ------------------------------------------------------------------------------------------------------------
    // Character queries
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sweeps every shape of <paramref name="record"/> from the given pose along <paramref name="motion"/>; the closest
    /// hit wins. A body already touching is hit at fraction 0, with its surface normal where one can be found.
    /// </summary>
    internal bool CastBody(BodyRecord3D record, Vector3 position, Quaternion rotation, Vector3 motion, out BodyCastHit3D hit)
    {
        hit = default;
        if (!record.HasBody || motion.LengthSquared() < 1e-14f)
            return false;
        FlushForQuery();
        return _backend.CastBody(record, position, rotation, motion, out hit);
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
        pushed = false;
        if (!record.HasBody)
            return 0;
        FlushForQuery();
        return _backend.RecoverBody(record, ref position, rotation, margin, contacts, out pushed);
    }

    /// <summary>
    /// Moves a character body that a cast left a little short of <paramref name="collider"/> onto the safe margin
    /// (ADR 0128); gaps larger than <paramref name="maxGap"/> beyond the margin are left alone. Returns true if the body
    /// moved.
    /// </summary>
    internal bool SettleBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, CollisionObject3D collider, float maxGap)
    {
        if (!record.HasBody || collider.Record is not { HasBody: true, Removed: false } other)
            return false;
        FlushForQuery();
        return _backend.SettleBody(record, ref position, rotation, margin, other, maxGap);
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
                PhysicsBodyKind.Dynamic => record.IsSleeping ? SleepingColor : DynamicColor,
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

    /// <summary>Destroys the simulation; the space's objects are detached from it.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var record in _records)
        {
            record.Removed = true;
            record.Node.Record = null;
            record.HasBody = false;
            record.JitterBody = null;
        }

        foreach (var joint in _joints)
        {
            joint.Removed = true;
            _backend.RemoveJoint(joint); // it has memory of its own on Jolt
            joint.HasJoint = false;
            joint.A = joint.B = null;
            joint.Node.Record = null;
        }

        _records.Clear();
        _moving.Clear();
        _areas.Clear();
        _monitors.Clear();
        _gravityScaled.Clear();
        _dirty.Clear();
        _waitingMoves.Clear();
        _joints.Clear();
        _dirtyJoints.Clear();
        _brokenJoints.Clear();
        _breakable.Clear();
        if (ReferenceEquals(World3D.PhysicsSpace, this))
            World3D.PhysicsSpace = null;
        _backend.Dispose();
    }
}
