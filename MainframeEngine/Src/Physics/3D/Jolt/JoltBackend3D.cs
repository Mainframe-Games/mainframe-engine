using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What <see cref="JoltBackend3D"/> keeps for a <see cref="BodyRecord3D"/>: its body (areas have none) and its shape.</summary>
internal sealed class JoltBody3D
{
    public uint Id = MfJolt.NoBody;

    /// <summary>Index of the body's state, and its user data in Jolt.</summary>
    public int Slot = -1;

    /// <summary>All parts as one shape; null without parts.</summary>
    public JoltShape? Shape;
    public readonly List<JoltPart> Parts = [];
    public readonly List<JoltShape> PartShapes = []; // keeps what Parts points to
    public readonly List<CollisionShape3D> Owners = []; // by part
    public float Friction;
    public float Restitution;
    public JoltBodySettings Settings;
}

/// <summary>
/// The Jolt simulation under a <see cref="PhysicsSpace3D"/>: bodies with their shapes, joints, the step, what touches what, and the queries (ADRs 0342,
/// 0343). The space keeps the nodes' side (records, pending changes, interpolation, signals). Poses and velocities are copied out once after each step,
/// for the bodies that were awake, so reading them calls nothing; a change goes to Jolt and into the copy.
/// </summary>
/// <remarks>
/// Bodies are named by their <see cref="BodyRecord3D"/>. All calls come from the main thread, between steps, except that <see cref="RayCast"/> may run on
/// several threads at once. A call that takes a record with a body needs <see cref="BodyRecord3D.HasBody"/>, except where it says otherwise. Nothing here
/// allocates in steady state.
/// </remarks>
internal sealed partial class JoltBackend3D : IDisposable
{
    private const int BodiesPerWorker = 300;
    private const int OptimizeAfter = 256;
    private const int MostHits = 64; // around a character

    private struct State
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Linear;
        public Vector3 Angular;
        public long AwakeAt; // the last step after which it was awake, or the current one when something woke it since
        public uint Layer;
        public JoltMotion Motion;
    }

    private readonly PhysicsSettings3D _settings;
    private readonly JoltWorld _world;
    private readonly JoltShape _empty = JoltShape.Empty();
    private readonly Stack<int> _free = new();
    private BodyRecord3D?[] _records = new BodyRecord3D?[256];
    private State[] _states = new State[256];
    private uint[] _bodies = new uint[256]; // Jolt's ids, by slot
    private Entity[] _entities = new Entity[256]; // whose body it is, when it is not a record's
    private int _slots;
    private uint[] _awake = new uint[256]; // bodies that were awake after the last step
    private int[] _awakeSlots = new int[256];
    private int _awakeCount;
    private int[] _asleepSlots = new int[256]; // those that no longer were
    private int _asleepCount;
    private JoltPose[] _poses = new JoltPose[256];
    private ulong[] _found = new ulong[64];
    private uint[] _ids = new uint[8];
    private int _added; // bodies since the search tree was last rebuilt
    private long _step;
    private JoltStepProblems _logged;

    public JoltBackend3D(PhysicsSettings3D settings)
    {
        _settings = settings;
        _world = new JoltWorld(new JoltWorldDesc
        {
            Gravity = settings.Gravity,
            VelocitySteps = (uint)settings.VelocitySteps,
            PositionSteps = (uint)settings.PositionSteps,
        });
        Gravity = settings.Gravity;
    }

    /// <summary>Gravity in m/s².</summary>
    public Vector3 Gravity
    {
        get;
        set
        {
            field = value;
            _world.SetGravity(value);
        }
    }

    /// <summary>Bodies currently awake.</summary>
    public int ActiveBodyCount => _world.ActiveCount;

    // ------------------------------------------------------------------------------------------------------------
    // Bodies
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Creates the record's body, of the record's kind and without shapes (not for areas).</summary>
    public void CreateBody(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        var body = record.Jolt = new JoltBody3D();
        body.Slot = TakeSlot();
        _records[body.Slot] = record;
        _states[body.Slot] = new State
        {
            Position = position,
            Rotation = rotation,
            AwakeAt = record.Kind == PhysicsBodyKind.Static ? -1 : _step,
            Layer = record.Layer,
            Motion = MotionOf(record.Kind),
        };
        var desc = new JoltBodyDesc
        {
            Shape = _empty.Pointer,
            UserData = (ulong)body.Slot,
            Position = position,
            Rotation = rotation,
            Layer = record.Layer,
            Mask = record.Mask,
            Group = (uint)record.Group,
            Motion = MotionOf(record.Kind),
            Flags = record.Node is RigidBody3D ? JoltBodyFlags.ChangesMotion : JoltBodyFlags.None,
            Mass = 1f,
        };
        _world.Add(MemoryMarshal.CreateReadOnlySpan(ref desc, 1), MemoryMarshal.CreateSpan(ref body.Id, 1));
        _bodies[body.Slot] = body.Id;
        _added++;
    }

    private int TakeSlot()
    {
        if (_free.TryPop(out var slot))
            return slot;
        slot = _slots++;
        if (slot == _records.Length)
        {
            Array.Resize(ref _records, slot * 2);
            Array.Resize(ref _states, slot * 2);
            Array.Resize(ref _bodies, slot * 2);
            Array.Resize(ref _entities, slot * 2);
        }

        return slot;
    }

    /// <summary>Removes the record's shapes and body (if any); bodies resting on it wake.</summary>
    public void Remove(BodyRecord3D record)
    {
        if (record.Jolt is not { } body)
            return;
        if (body.Slot >= 0)
        {
            _world.WakeNeighbours(body.Id);
            _world.Remove(MemoryMarshal.CreateReadOnlySpan(ref body.Id, 1));
            _records[body.Slot] = null;
            _bodies[body.Slot] = MfJolt.NoBody;
            _free.Push(body.Slot);
        }

        record.Jolt = null;
    }

    private static JoltMotion MotionOf(PhysicsBodyKind kind) => kind switch
    {
        PhysicsBodyKind.Static => JoltMotion.Static,
        PhysicsBodyKind.Dynamic => JoltMotion.Dynamic,
        _ => JoltMotion.Kinematic,
    };

    /// <summary>The record's <see cref="BodyRecord3D.Kind"/> changed.</summary>
    public void SetKind(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.WakeNeighbours(body.Id);
        _world.SetMotion(body.Id, MotionOf(record.Kind));
        Read(body);
        _states[body.Slot].Motion = MotionOf(record.Kind);
        _states[body.Slot].AwakeAt = record.Kind == PhysicsBodyKind.Static ? -1 : _step;
    }

    /// <summary>Applies the node's gravity scale, damping, CCD, sleeping and axis locks; damping is for steps of <paramref name="delta"/>.</summary>
    public void SetProperties(BodyRecord3D record, float delta)
    {
        var body = record.Jolt!;
        var settings = new JoltBodySettings { Mass = 1f, Flags = _settings.AllowDeactivation ? JoltBodyFlags.CanSleep : JoltBodyFlags.None };
        if (record.Node is RigidBody3D rigid)
        {
            settings.Mass = rigid.Mass;
            if (rigid.ContactMonitor)
                settings.Flags |= JoltBodyFlags.ReportsTouch;
            if (record.Kind == PhysicsBodyKind.Dynamic)
            {
                if (!rigid.CanSleep)
                    settings.Flags &= ~JoltBodyFlags.CanSleep;
                if (rigid.Ccd)
                    settings.Flags |= JoltBodyFlags.Continuous;
                settings.LockedAxes = rigid.AxisLocks;
                settings.LinearDamping = Damping(rigid.LinearDamp, delta);
                settings.AngularDamping = Damping(rigid.AngularDamp, delta);
                settings.GravityFactor = rigid.GravityScale;
            }
        }

        body.Settings = settings;
        Send(body);
    }

    // Jolt takes c · Δt off a velocity in a step; this c leaves e^(−d·Δt) of it, as damping does at any step rate.
    private static float Damping(float perSecond, float delta) => (1f - MathF.Exp(-perSecond * delta)) / delta;

    /// <summary>Wakes the body and what is within 5 cm of it.</summary>
    public void WakeNeighbours(BodyRecord3D record) => _world.WakeNeighbours(record.Jolt!.Id);

    private void Send(JoltBody3D body)
    {
        body.Settings.Friction = body.Friction;
        body.Settings.Restitution = body.Restitution;
        _world.Set(body.Id, body.Settings);
    }

    public void SetMaterial(BodyRecord3D record, float friction, float restitution)
    {
        var body = record.Jolt!;
        body.Friction = friction;
        body.Restitution = restitution;
        Send(body);
    }

    /// <summary>The record's layer, mask or group changed: contacts it no longer allows end now, and what touched it wakes.</summary>
    public void OnFilterChanged(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.WakeNeighbours(body.Id);
        _world.SetFilter(body.Id, record.Layer, record.Mask, (uint)record.Group);
        _states[body.Slot].Layer = record.Layer;
        if (record.Kind != PhysicsBodyKind.Static)
            Wake(record);
    }

    /// <summary>The record's <see cref="BodyRecord3D.Excluded"/> changed. When it <paramref name="grew"/>, contacts it no longer allows end now.</summary>
    public void OnExclusionsChanged(BodyRecord3D record, bool grew)
    {
        var excluded = record.Excluded;
        var count = 0;
        if (excluded is not null)
        {
            if (_ids.Length < excluded.Length)
                _ids = new uint[excluded.Length * 2];
            foreach (var other in excluded)
                if (other.Jolt is { Slot: >= 0 } body)
                    _ids[count++] = body.Id;
        }

        _world.SetExcluded(record.Jolt!.Id, _ids.AsSpan(0, count));
        if (record.Kind != PhysicsBodyKind.Static)
            Wake(record);
    }

    public void GetPose(BodyRecord3D record, out Vector3 position, out Quaternion rotation)
    {
        ref var state = ref _states[record.Jolt!.Slot];
        position = state.Position;
        rotation = state.Rotation;
    }

    /// <summary>Moves the body there at once; its velocities are kept, and it wakes unless it is static.</summary>
    public void SetPose(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        var body = record.Jolt!;
        ref var state = ref _states[body.Slot];
        if (record.Kind == PhysicsBodyKind.Static)
            _world.WakeNeighbours(body.Id); // what rests on it falls or is pushed
        state.Position = position;
        state.Rotation = rotation;
        _world.SetPlace(body.Id, new JoltPlace(position, rotation));
        if (record.Kind != PhysicsBodyKind.Static)
            Wake(record);
    }

    public Vector3 GetLinearVelocity(BodyRecord3D record) => _states[record.Jolt!.Slot].Linear;

    public Vector3 GetAngularVelocity(BodyRecord3D record) => _states[record.Jolt!.Slot].Angular;

    public void SetLinearVelocity(BodyRecord3D record, Vector3 velocity) => SetVelocity(record, velocity, _states[record.Jolt!.Slot].Angular);

    public void SetAngularVelocity(BodyRecord3D record, Vector3 velocity) => SetVelocity(record, _states[record.Jolt!.Slot].Linear, velocity);

    /// <summary>Both velocities at once: how a kinematic body is driven each step.</summary>
    public void SetVelocity(BodyRecord3D record, Vector3 linear, Vector3 angular)
    {
        var body = record.Jolt!;
        ref var state = ref _states[body.Slot];
        if (state.Linear == linear && state.Angular == angular)
            return; // most characters and kinematic bodies in most steps
        state.Linear = linear;
        state.Angular = angular;
        _world.SetVelocity(body.Id, linear, angular);
        if (linear != Vector3.Zero || angular != Vector3.Zero)
            state.AwakeAt = _step;
    }

    public bool IsAwake(BodyRecord3D record) => _states[record.Jolt!.Slot].AwakeAt == _step;

    public void Wake(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.Wake(body.Id);
        _states[body.Slot].AwakeAt = _step;
    }

    /// <summary>A force (N) for the next step at a world position (null: the centre of mass); wakes the body.</summary>
    public void AddForce(BodyRecord3D record, Vector3 force, Vector3? position)
    {
        _world.AddForce(record.Jolt!.Id, force, position);
        _states[record.Jolt.Slot].AwakeAt = _step;
    }

    /// <summary>An impulse (N·s) now at a world position (null: the centre of mass); wakes the body.</summary>
    public void AddImpulse(BodyRecord3D record, Vector3 impulse, Vector3? position)
    {
        var body = record.Jolt!;
        _world.AddImpulse(body.Id, impulse, position);
        Read(body);
        _states[body.Slot].AwakeAt = _step;
    }

    /// <summary>A torque (N·m) for the next step; wakes the body.</summary>
    public void AddTorque(BodyRecord3D record, Vector3 torque)
    {
        _world.AddTorque(record.Jolt!.Id, torque);
        _states[record.Jolt.Slot].AwakeAt = _step;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shapes
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <paramref name="shape"/> will be added under <paramref name="linear"/> before the next step or query: a large one is made on the job
    /// workers meanwhile (ADR 0346).
    /// </summary>
    public static void BuildAhead(Shape3D shape, in Basis linear) => JoltShapes.BuildAhead(shape, linear);

    public static void ClearShapes(BodyRecord3D record)
    {
        var body = record.Jolt ??= new JoltBody3D(); // an area gets here first
        body.Parts.Clear();
        body.PartShapes.Clear();
        body.Owners.Clear();
        body.Shape = null;
    }

    /// <summary>
    /// Adds <paramref name="shape"/> under <paramref name="linear"/> (rotation and scale) and <paramref name="translation"/>
    /// in the record's space, and returns how many shapes that made. Throws <see cref="ArgumentException"/> or
    /// <see cref="InvalidOperationException"/>, having added nothing, for a degenerate shape.
    /// </summary>
    public static int AddShape(BodyRecord3D record, CollisionShape3D owner, Shape3D shape, in Basis linear, Vector3 translation)
    {
        var body = record.Jolt!;
        var made = JoltShapes.Get(shape, linear, out var rotation);
        body.Parts.Add(new JoltPart { Shape = made.Pointer, Position = translation, Rotation = rotation });
        body.PartShapes.Add(made);
        body.Owners.Add(owner);
        return 1;
    }

    /// <summary>The record's shapes are complete (after <see cref="ClearShapes"/> and the <see cref="AddShape"/> calls).</summary>
    public void OnShapesAdded(BodyRecord3D record)
    {
        var body = record.Jolt!;
        if (body.Parts is [{ Position: var position, Rotation.IsIdentity: true }] && position == Vector3.Zero)
            body.Shape = body.PartShapes[0]; // shared with every body like it
        else if (body.Parts.Count > 0)
            body.Shape = JoltShape.Compound(CollectionsMarshal.AsSpan(body.Parts));
        if (body.Slot < 0)
            return;
        _world.WakeNeighbours(body.Id);
        _world.SetShape(body.Id, body.Shape ?? _empty);
        _world.WakeNeighbours(body.Id);
    }

    /// <summary>
    /// Mass (kg), with the inertia its shapes give it. Throws <see cref="ArgumentException"/> or
    /// <see cref="InvalidOperationException"/> when they give none.
    /// </summary>
    public void SetMass(BodyRecord3D record, float mass)
    {
        record.Jolt!.Settings.Mass = mass;
        Send(record.Jolt);
    }

    public void SetUnitInertia(BodyRecord3D record, float mass) => SetMass(record, mass);

    // ------------------------------------------------------------------------------------------------------------
    // Joints
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Joins <see cref="JointRecord3D.A"/> and <see cref="JointRecord3D.B"/> (null: the world) at the record's frames.
    /// <see cref="SetJoint"/> follows. Throws <see cref="ArgumentException"/> for degenerate data.
    /// </summary>
    public void CreateJoint(JointRecord3D record) =>
        record.Jolt = record.Node is BoneDrive3D ? _world.AddPull(IdOf(record.A), IdOf(record.B)) : _world.AddJoint(Describe(record));

    private static JoltJointDesc Describe(JointRecord3D record)
    {
        var joint = new JoltJointDesc
        {
            Body1 = IdOf(record.A),
            Body2 = IdOf(record.B),
            Frame1 = new JoltPlace(record.FramePositionA, record.FrameRotationA),
            Frame2 = new JoltPlace(record.FramePositionB, record.FrameRotationB),
        };
        record.Node.Describe(record, ref joint);
        return joint;
    }

    /// <summary>Does nothing for a joint that was not created.</summary>
    public void RemoveJoint(JointRecord3D record)
    {
        if (record.Jolt != 0)
            _world.RemoveJoint(record.Jolt);
        record.Jolt = 0;
    }

    public static void SetJointEnabled(JointRecord3D record, bool enabled) => JoltWorld.SetJointEnabled(record.Jolt, enabled);

    /// <summary>Takes the limits, motors and springs from the node.</summary>
    public static void SetJoint(JointRecord3D record)
    {
        if (record.Node is BoneDrive3D drive)
            SetPull(record, drive.Pull);
        else
            JoltWorld.SetJoint(record.Jolt, Describe(record));
    }

    /// <summary>The target and strength of a <see cref="BoneDrive3D"/>.</summary>
    public static void SetPull(JointRecord3D record, in JointPull3D pull) => SetPull(record.Jolt, pull);

    /// <summary>The target and strength of a pull, for the next step; wakes nothing.</summary>
    public static void SetPull(nint joint, in JointPull3D pull) => JoltWorld.SetPull(joint, new JoltPull
    {
        Target = new JoltPlace(pull.TargetPosition, pull.TargetRotation),
        AngularFrequency = pull.AngularFrequency,
        AngularDamping = pull.AngularDampingRatio,
        MaxTorque = pull.MaxTorque,
        LinearFrequency = pull.LinearFrequency,
        LinearDamping = pull.LinearDampingRatio,
        MaxForce = pull.MaxForce,
    });

    /// <summary>What the joint applied in the last substep.</summary>
    public static JointLoad3D GetJointLoad(JointRecord3D record) => JoltWorld.ReadJoint(record.Jolt);

    // ------------------------------------------------------------------------------------------------------------
    // Stepping
    // ------------------------------------------------------------------------------------------------------------

    public void Step(float delta)
    {
        if (_added >= OptimizeAfter)
        {
            _world.Optimize();
            _added = 0;
        }

        var workers = Math.Min(_world.ActiveCount / BodiesPerWorker, _settings.MaxWorkers);
        var problems = _world.Step(delta, _settings.SubstepCount, workers) & ~_logged;
        if (problems != JoltStepProblems.None)
        {
            _logged |= problems;
            Log.Error($"[Physics] Too many bodies touch each other ({problems}); some contacts were ignored.");
        }

        _step++;
        ReadAwake();
    }

    private void ReadAwake()
    {
        var count = _world.ActiveCount;
        if (_poses.Length < Math.Max(count, _awakeCount))
            _poses = new JoltPose[Math.Max(count, _awakeCount) * 2];
        var poses = _poses.AsSpan(0, count);
        _world.ReadActive(poses);
        foreach (ref readonly var pose in poses)
        {
            ref var state = ref _states[pose.UserData];
            state.Position = pose.Position;
            state.Rotation = pose.Rotation;
            state.Linear = pose.LinearVelocity;
            state.Angular = pose.AngularVelocity;
            state.AwakeAt = _step;
        }

        // The step in which a body falls asleep may still have moved it.
        var asleep = 0;
        if (_ids.Length < _awakeCount)
            _ids = new uint[_awakeCount * 2];
        if (_asleepSlots.Length < _awakeCount)
            _asleepSlots = new int[_awakeCount * 2];
        for (var i = 0; i < _awakeCount; i++)
        {
            var slot = _awakeSlots[i];
            if (_states[slot].AwakeAt == _step || _bodies[slot] != _awake[i])
                continue;
            _asleepSlots[asleep] = slot;
            _ids[asleep++] = _awake[i];
        }

        _asleepCount = asleep;
        if (_awake.Length < count)
        {
            _awake = new uint[count * 2];
            _awakeSlots = new int[count * 2];
        }

        for (var i = 0; i < count; i++)
        {
            _awake[i] = poses[i].Body;
            _awakeSlots[i] = (int)poses[i].UserData;
        }

        _awakeCount = count;
        if (asleep > 0)
            ReadAsleep(_ids.AsSpan(0, asleep));
    }

    // Of the bodies that were awake a step ago: the ones that are not any more.
    private void ReadAsleep(ReadOnlySpan<uint> before)
    {
        var poses = _poses.AsSpan(0, before.Length);
        _world.ReadPoses(before, poses);
        foreach (ref readonly var pose in poses)
        {
            if (pose.Body == MfJolt.NoBody)
                continue;
            ref var state = ref _states[pose.UserData];
            state.Position = pose.Position;
            state.Rotation = pose.Rotation;
            state.Linear = pose.LinearVelocity;
            state.Angular = pose.AngularVelocity;
        }
    }

    private void Read(JoltBody3D body)
    {
        var pose = default(JoltPose);
        _world.ReadPoses(MemoryMarshal.CreateReadOnlySpan(ref body.Id, 1), MemoryMarshal.CreateSpan(ref pose, 1));
        ref var state = ref _states[body.Slot];
        state.Linear = pose.LinearVelocity;
        state.Angular = pose.AngularVelocity;
    }

    /// <summary>Adds the bodies touching <paramref name="record"/>'s after the step (one may come twice).</summary>
    public void CollectTouching(BodyRecord3D record, List<BodyRecord3D> results)
    {
        int count;
        while ((count = _world.ReadTouching(record.Jolt!.Id, _found)) > _found.Length)
            _found = new ulong[count * 2];
        Collect(count, results);
    }

    /// <summary>Adds each body on a layer of the area's mask that overlaps the area, once.</summary>
    public void CollectBodiesInArea(BodyRecord3D area, List<BodyRecord3D> results)
    {
        if (area.Jolt?.Shape is not { } shape)
            return;
        int count;
        while ((count = _world.OverlapShape(shape, PlaceOf(area), area.Mask, MfJolt.NoBody, _found)) > _found.Length)
            _found = new ulong[count * 2];
        Collect(count, results);
    }

    private void Collect(int count, List<BodyRecord3D> results)
    {
        for (var i = 0; i < count; i++)
            if (_records[_found[i]] is { Removed: false } other)
                results.Add(other);
    }

    public static bool AreasOverlap(BodyRecord3D area, BodyRecord3D other) =>
        area.Jolt?.Shape is { } first && other.Jolt?.Shape is { } second && JoltWorld.Overlap(first, PlaceOf(area), second, PlaceOf(other));

    private static JoltPlace PlaceOf(BodyRecord3D area) => new(area.CurrentPosition, area.CurrentRotation);

    // ------------------------------------------------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------------------------------------------------

    public static uint IdOf(BodyRecord3D? record) => record?.Jolt?.Id ?? MfJolt.NoBody;

    /// <summary>The node whose body it is; null for an entity's.</summary>
    public CollisionObject3D? NodeOf(int slot) => _records[slot]?.Node;

    private CollisionShape3D? OwnerOf(int slot, uint part) =>
        _records[slot]?.Jolt is { } body && part < body.Owners.Count ? body.Owners[(int)part] : null;

    public bool RayCast(Vector3 from, Vector3 direction, out RayHit3D hit, uint mask, uint exclude, bool hitFromInside)
    {
        var ray = new JoltRay
        {
            From = from,
            Along = direction,
            Mask = mask,
            Exclude = exclude,
            Flags = hitFromInside ? JoltRayFlags.None : JoltRayFlags.SkipsInside,
        };
        var result = default(JoltRayHit);
        _world.CastRays(MemoryMarshal.CreateReadOnlySpan(ref ray, 1), MemoryMarshal.CreateSpan(ref result, 1));
        if (result.Body == MfJolt.NoBody)
        {
            hit = default;
            return false;
        }

        var slot = (int)result.UserData;
        hit = new RayHit3D(NodeOf(slot), OwnerOf(slot, result.Part), result.Position, result.Normal, result.Fraction) { Entity = EntityOf(slot) };
        return true;
    }

    public bool ShapeCast(Shape3D shape, Vector3 position, Quaternion rotation, Vector3 motion, out ShapeCastHit3D hit, uint mask,
        uint exclude)
    {
        if (!_world.CastShape(JoltShapes.GetQuery(shape), new JoltPlace(position, rotation), motion, mask, exclude, out var result))
        {
            hit = default;
            return false;
        }

        var slot = (int)result.UserData;
        hit = new ShapeCastHit3D(NodeOf(slot), OwnerOf(slot, result.Part), result.Position, result.Fraction > 0f ? result.Normal : Vector3.Zero, result.Fraction)
        {
            Entity = EntityOf(slot),
        };
        return true;
    }

    public int IntersectShape(Shape3D shape, Vector3 position, Quaternion rotation, List<CollisionObject3D> results, uint mask,
        BodyRecord3D? exclude)
    {
        var query = JoltShapes.GetQuery(shape);
        int count;
        while ((count = _world.OverlapShape(query, new JoltPlace(position, rotation), mask, IdOf(exclude), _found)) > _found.Length)
            _found = new ulong[count * 2];
        return Collect(count, results);
    }

    public int IntersectPoint(Vector3 point, List<CollisionObject3D> results, uint mask, BodyRecord3D? exclude)
    {
        int count;
        while ((count = _world.OverlapPoint(point, mask, IdOf(exclude), _found)) > _found.Length)
            _found = new ulong[count * 2];
        return Collect(count, results);
    }

    private int Collect(int count, List<CollisionObject3D> results)
    {
        var added = 0;
        for (var i = 0; i < count; i++)
        {
            if (_records[_found[i]] is not { Removed: false } record || results.Contains(record.Node))
                continue;
            results.Add(record.Node);
            added++;
        }

        return added;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Character queries: they only read, so several threads may ask
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first body in the way of a shape that moves along <paramref name="motion"/>. One it touches already is hit at fraction 0, with its
    /// surface normal where one can be found.
    /// </summary>
    public bool Cast(in MovingShape3D moving, Vector3 position, Quaternion rotation, Vector3 motion, out JoltShapeHit hit)
    {
        hit = default;
        return motion.LengthSquared() >= 1e-14f &&
            _world.CastShape(moving.Shape, new JoltPlace(position, rotation), motion, moving.Mask, moving.Body, out hit);
    }

    /// <summary>The first body along a ray; one that it starts in is hit at once, with no normal.</summary>
    public bool CastRay(Vector3 from, Vector3 along, in MovingShape3D exclude, out JoltRayHit hit)
    {
        var ray = new JoltRay { From = from, Along = along, Mask = exclude.Mask, Exclude = exclude.Body };
        hit = default;
        _world.CastRays(new ReadOnlySpan<JoltRay>(in ray), new Span<JoltRayHit>(ref hit));
        return hit.Body != MfJolt.NoBody;
    }

    /// <summary>
    /// Pushes <paramref name="position"/> out of everything the shape penetrates or comes closer to than <paramref name="margin"/>, leaving that
    /// much clearance. Everything within the margin counts as a contact (that is how a resting character stays "on the floor"). Returns how many
    /// were found, up to the length of <paramref name="contacts"/>.
    /// </summary>
    [SkipLocalsInit]
    public int Recover(in MovingShape3D moving, ref Vector3 position, Quaternion rotation, float margin, Span<CharacterContact3D> contacts, out bool pushed)
    {
        pushed = false;
        Span<JoltShapeHit> hits = stackalloc JoltShapeHit[MostHits];
        var count = Math.Min(MostHits, _world.CollideShape(moving.Shape, new JoltPlace(position, rotation), margin * 2f, moving.Mask, moving.Body, hits));
        var found = 0;
        var moved = Vector3.Zero;
        for (var i = 0; i < count; i++)
        {
            ref readonly var hit = ref hits[i];
            if (hit.Normal == Vector3.Zero)
                continue;
            // What the hits before this one already moved the body counts, so two floors push it up once.
            var push = hit.Depth + margin - Vector3.Dot(moved, hit.Normal);
            if (push > 0f)
            {
                moved += hit.Normal * push;
                pushed = true;
            }

            if (found < contacts.Length)
                contacts[found++] = new CharacterContact3D { Normal = hit.Normal, Point = hit.Position, Slot = (int)hit.UserData };
        }

        position += moved;
        return found;
    }

    /// <summary>
    /// Moves a character that a cast left a little short of the body in <paramref name="slot"/> onto the safe margin (ADR 0128); gaps larger than
    /// <paramref name="maxGap"/> beyond the margin are left alone.
    /// </summary>
    [SkipLocalsInit]
    public void Settle(in MovingShape3D moving, ref Vector3 position, Quaternion rotation, float margin, int slot, float maxGap)
    {
        Span<JoltShapeHit> hits = stackalloc JoltShapeHit[MostHits];
        var count = Math.Min(MostHits, _world.CollideShape(moving.Shape, new JoltPlace(position, rotation), margin + maxGap, moving.Mask, moving.Body, hits));
        for (var i = 0; i < count; i++)
        {
            ref readonly var hit = ref hits[i]; // the closest first
            if (hit.UserData != (ulong)slot)
                continue;
            if (-hit.Depth > margin && hit.Normal != Vector3.Zero)
                position -= hit.Normal * (-hit.Depth - margin);
            return;
        }
    }

    /// <summary>Whether the body in <paramref name="slot"/> takes along what stands on it: it can move, and is on one of <paramref name="layers"/>.</summary>
    public bool Carries(int slot, uint layers) => _states[slot].Motion != JoltMotion.Static && (_states[slot].Layer & layers) != 0;

    /// <summary>How far the body in <paramref name="slot"/> takes a point that rides it in a step of <paramref name="delta"/> seconds.</summary>
    /// <param name="slot">The body's slot.</param>
    /// <param name="point">The point.</param>
    /// <param name="delta">Seconds.</param>
    /// <param name="inStep">The velocities are those of the coming step. Otherwise a node's body is asked, whose node may have moved since the last one.</param>
    public Vector3 Displacement(int slot, Vector3 point, float delta, bool inStep)
    {
        ref readonly var state = ref _states[slot];
        if (!inStep && _records[slot] is { } record)
            return record.PlatformDisplacement(point, delta);
        return state.Motion == JoltMotion.Static ? Vector3.Zero : Displacement(point - state.Position, state.Linear, state.Angular, delta);
    }

    /// <summary>How far a point <paramref name="offset"/> from a body's middle goes with its velocities.</summary>
    public static Vector3 Displacement(Vector3 offset, Vector3 linear, Vector3 angular, float delta)
    {
        var angle = angular.Length() * delta;
        var turned = angle > 1e-9f ? Vector3.Transform(offset, Quaternion.CreateFromAxisAngle(Vector3.Normalize(angular), angle)) : offset;
        return turned - offset + linear * delta;
    }

    public void Dispose()
    {
        _world.Dispose();
        _empty.Dispose();
    }
}

/// <summary>Impulses of a joint in one substep: N·s and N·m·s. Angular motors do not count (ADR 0211).</summary>
internal readonly record struct JointLoad3D(float LinearImpulse, float AngularImpulse);

/// <summary>Body B's target pose in body A's space and how strongly it is drawn there; a frequency or maximum of 0 turns a part off.</summary>
internal record struct JointPull3D
{
    public Quaternion TargetRotation;
    public Vector3 TargetPosition;
    public float AngularFrequency, AngularDampingRatio, MaxTorque;
    public float LinearFrequency, LinearDampingRatio, MaxForce;
}
