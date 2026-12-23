using System.Numerics;
using System.Runtime.InteropServices;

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
/// <see cref="PhysicsBackend3D"/> on Jolt (ADR 0343). Poses and velocities are copied out once after each step, for the bodies that were awake, so
/// reading them calls nothing; a change goes to Jolt and into the copy.
/// </summary>
internal sealed class JoltBackend3D : PhysicsBackend3D
{
    private const int BodiesPerWorker = 300;
    private const int OptimizeAfter = 256;

    private struct State
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Linear;
        public Vector3 Angular;
        public long AwakeAt; // the last step after which it was awake, or the current one when something woke it since
    }

    private readonly PhysicsSettings3D _settings;
    private readonly JoltWorld _world;
    private readonly JoltShape _empty = JoltShape.Empty();
    private readonly Stack<int> _free = new();
    private BodyRecord3D?[] _records = new BodyRecord3D?[256];
    private State[] _states = new State[256];
    private int _slots;
    private uint[] _awake = new uint[256]; // bodies that were awake after the last step
    private int[] _awakeSlots = new int[256];
    private int _awakeCount;
    private JoltPose[] _poses = new JoltPose[256];
    private ulong[] _found = new ulong[64];
    private uint[] _ids = new uint[8];
    private readonly JoltShapeHit[] _hits = new JoltShapeHit[64];
    private int _added; // bodies since the search tree was last rebuilt
    private long _step;
    private JoltStepProblems _logged;

    public JoltBackend3D(PhysicsSettings3D settings)
    {
        _settings = settings;
        _world = new JoltWorld(new JoltWorldDesc { Gravity = settings.Gravity });
        Gravity = settings.Gravity;
    }

    public override Vector3 Gravity
    {
        get;
        set
        {
            field = value;
            _world.SetGravity(value);
        }
    }

    public override int ActiveBodyCount => _world.ActiveCount;

    // ------------------------------------------------------------------------------------------------------------
    // Bodies
    // ------------------------------------------------------------------------------------------------------------

    public override void CreateBody(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        var body = record.Jolt = new JoltBody3D();
        if (!_free.TryPop(out body.Slot))
            body.Slot = _slots++;
        if (body.Slot == _records.Length)
        {
            Array.Resize(ref _records, body.Slot * 2);
            Array.Resize(ref _states, body.Slot * 2);
        }

        _records[body.Slot] = record;
        _states[body.Slot] = new State { Position = position, Rotation = rotation, AwakeAt = record.Kind == PhysicsBodyKind.Static ? -1 : _step };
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
        _added++;
    }

    public override void Remove(BodyRecord3D record)
    {
        if (record.Jolt is not { } body)
            return;
        if (body.Slot >= 0)
        {
            _world.WakeNeighbours(body.Id);
            _world.Remove(MemoryMarshal.CreateReadOnlySpan(ref body.Id, 1));
            _records[body.Slot] = null;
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

    public override void SetKind(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.WakeNeighbours(body.Id);
        _world.SetMotion(body.Id, MotionOf(record.Kind));
        Read(body);
        _states[body.Slot].AwakeAt = record.Kind == PhysicsBodyKind.Static ? -1 : _step;
    }

    public override void SetProperties(BodyRecord3D record, float delta)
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

    private void Send(JoltBody3D body)
    {
        body.Settings.Friction = body.Friction;
        body.Settings.Restitution = body.Restitution;
        _world.Set(body.Id, body.Settings);
    }

    public override void SetMaterial(BodyRecord3D record, float friction, float restitution)
    {
        var body = record.Jolt!;
        body.Friction = friction;
        body.Restitution = restitution;
        Send(body);
    }

    public override void OnContactMonitorChanged(BodyRecord3D record, float delta) => SetProperties(record, delta);

    public override void OnFilterChanged(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.WakeNeighbours(body.Id);
        _world.SetFilter(body.Id, record.Layer, record.Mask, (uint)record.Group);
        if (record.Kind != PhysicsBodyKind.Static)
            Wake(record);
    }

    public override void OnExclusionsChanged(BodyRecord3D record, bool grew)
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

    public override void GetPose(BodyRecord3D record, out Vector3 position, out Quaternion rotation)
    {
        ref var state = ref _states[record.Jolt!.Slot];
        position = state.Position;
        rotation = state.Rotation;
    }

    public override void SetPose(BodyRecord3D record, Vector3 position, Quaternion rotation)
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

    public override Vector3 GetLinearVelocity(BodyRecord3D record) => _states[record.Jolt!.Slot].Linear;

    public override Vector3 GetAngularVelocity(BodyRecord3D record) => _states[record.Jolt!.Slot].Angular;

    public override void SetLinearVelocity(BodyRecord3D record, Vector3 velocity) => SetVelocity(record, velocity, _states[record.Jolt!.Slot].Angular);

    public override void SetAngularVelocity(BodyRecord3D record, Vector3 velocity) => SetVelocity(record, _states[record.Jolt!.Slot].Linear, velocity);

    public override void SetVelocity(BodyRecord3D record, Vector3 linear, Vector3 angular)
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

    public override bool IsAwake(BodyRecord3D record) => _states[record.Jolt!.Slot].AwakeAt == _step;

    public override void Wake(BodyRecord3D record)
    {
        var body = record.Jolt!;
        _world.Wake(body.Id);
        _states[body.Slot].AwakeAt = _step;
    }

    public override void AddForce(BodyRecord3D record, Vector3 force, Vector3? position)
    {
        _world.AddForce(record.Jolt!.Id, force, position);
        _states[record.Jolt.Slot].AwakeAt = _step;
    }

    public override void AddImpulse(BodyRecord3D record, Vector3 impulse, Vector3? position)
    {
        var body = record.Jolt!;
        _world.AddImpulse(body.Id, impulse, position);
        Read(body);
        _states[body.Slot].AwakeAt = _step;
    }

    public override void AddTorque(BodyRecord3D record, Vector3 torque)
    {
        _world.AddTorque(record.Jolt!.Id, torque);
        _states[record.Jolt.Slot].AwakeAt = _step;
    }

    // Jolt scales gravity by itself (SetProperties).
    public override void AddScaledGravity(List<BodyRecord3D> records)
    {
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shapes
    // ------------------------------------------------------------------------------------------------------------

    public override void BuildAhead(Shape3D shape, in Basis linear) => JoltShapes.BuildAhead(shape, linear);

    public override void ClearShapes(BodyRecord3D record)
    {
        var body = record.Jolt ??= new JoltBody3D(); // an area gets here first
        body.Parts.Clear();
        body.PartShapes.Clear();
        body.Owners.Clear();
        body.Shape = null;
    }

    public override int AddShape(BodyRecord3D record, CollisionShape3D owner, Shape3D shape, in Basis linear, Vector3 translation)
    {
        var body = record.Jolt!;
        var made = JoltShapes.Get(shape, linear, out var rotation);
        body.Parts.Add(new JoltPart { Shape = made.Pointer, Position = translation, Rotation = rotation });
        body.PartShapes.Add(made);
        body.Owners.Add(owner);
        return 1;
    }

    public override void OnShapesAdded(BodyRecord3D record)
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

    public override void SetMass(BodyRecord3D record, float mass)
    {
        record.Jolt!.Settings.Mass = mass;
        Send(record.Jolt);
    }

    public override void SetUnitInertia(BodyRecord3D record, float mass) => SetMass(record, mass);

    // ------------------------------------------------------------------------------------------------------------
    // Joints
    // ------------------------------------------------------------------------------------------------------------

    public override void CreateJoint(JointRecord3D record) =>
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

    public override void RemoveJoint(JointRecord3D record)
    {
        if (record.Jolt != 0)
            _world.RemoveJoint(record.Jolt);
        record.Jolt = 0;
    }

    public override void SetJointEnabled(JointRecord3D record, bool enabled) => JoltWorld.SetJointEnabled(record.Jolt, enabled);

    public override void SetJoint(JointRecord3D record)
    {
        if (record.Node is BoneDrive3D drive)
            SetPull(record, drive.Pull);
        else
            JoltWorld.SetJoint(record.Jolt, Describe(record));
    }

    public override void SetPull(JointRecord3D record, in JointPull3D pull) => JoltWorld.SetPull(record.Jolt, new JoltPull
    {
        Target = new JoltPlace(pull.TargetPosition, pull.TargetRotation),
        AngularFrequency = pull.AngularFrequency,
        AngularDamping = pull.AngularDampingRatio,
        MaxTorque = pull.MaxTorque,
        LinearFrequency = pull.LinearFrequency,
        LinearDamping = pull.LinearDampingRatio,
        MaxForce = pull.MaxForce,
    });

    public override JointLoad3D GetJointLoad(JointRecord3D record) => JoltWorld.ReadJoint(record.Jolt);

    // ------------------------------------------------------------------------------------------------------------
    // Stepping
    // ------------------------------------------------------------------------------------------------------------

    public override void Step(float delta)
    {
        if (_added >= OptimizeAfter)
        {
            _world.Optimize();
            _added = 0;
        }

        var workers = _settings.MultiThreaded ? _world.ActiveCount / BodiesPerWorker : 0;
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
        for (var i = 0; i < _awakeCount; i++)
            if (_states[_awakeSlots[i]].AwakeAt != _step)
                _ids[asleep++] = _awake[i];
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

    public override void CollectTouching(BodyRecord3D record, List<BodyRecord3D> results)
    {
        int count;
        while ((count = _world.ReadTouching(record.Jolt!.Id, _found)) > _found.Length)
            _found = new ulong[count * 2];
        Collect(count, results);
    }

    public override void BeginAreaScan(List<BodyRecord3D> areas)
    {
    }

    public override void CollectBodiesInArea(BodyRecord3D area, List<BodyRecord3D> results)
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

    public override bool AreasOverlap(BodyRecord3D area, BodyRecord3D other) =>
        area.Jolt?.Shape is { } first && other.Jolt?.Shape is { } second && JoltWorld.Overlap(first, PlaceOf(area), second, PlaceOf(other));

    private static JoltPlace PlaceOf(BodyRecord3D area) => new(area.CurrentPosition, area.CurrentRotation);

    // ------------------------------------------------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------------------------------------------------

    public override bool ConcurrentQueries => true;

    private static uint IdOf(BodyRecord3D? record) => record?.Jolt?.Id ?? MfJolt.NoBody;

    private static CollisionShape3D? OwnerOf(BodyRecord3D record, uint part) => part < record.Jolt!.Owners.Count ? record.Jolt.Owners[(int)part] : null;

    public override bool RayCast(Vector3 from, Vector3 direction, out RayHit3D hit, uint mask, BodyRecord3D? exclude, bool hitFromInside)
    {
        var ray = new JoltRay
        {
            From = from,
            Along = direction,
            Mask = mask,
            Exclude = IdOf(exclude),
            Flags = hitFromInside ? JoltRayFlags.None : JoltRayFlags.SkipsInside,
        };
        var result = default(JoltRayHit);
        _world.CastRays(MemoryMarshal.CreateReadOnlySpan(ref ray, 1), MemoryMarshal.CreateSpan(ref result, 1));
        if (result.Body == MfJolt.NoBody || _records[result.UserData] is not { } record)
        {
            hit = default;
            return false;
        }

        hit = new RayHit3D(record.Node, OwnerOf(record, result.Part), result.Position, result.Normal, result.Fraction);
        return true;
    }

    public override bool ShapeCast(Shape3D shape, Vector3 position, Quaternion rotation, Vector3 motion, out ShapeCastHit3D hit, uint mask,
        BodyRecord3D? exclude)
    {
        if (!_world.CastShape(JoltShapes.GetQuery(shape), new JoltPlace(position, rotation), motion, mask, IdOf(exclude), out var result) ||
            _records[result.UserData] is not { } record)
        {
            hit = default;
            return false;
        }

        hit = new ShapeCastHit3D(record.Node, OwnerOf(record, result.Part), result.Position, result.Fraction > 0f ? result.Normal : Vector3.Zero, result.Fraction);
        return true;
    }

    public override int IntersectShape(Shape3D shape, Vector3 position, Quaternion rotation, List<CollisionObject3D> results, uint mask,
        BodyRecord3D? exclude)
    {
        var query = JoltShapes.GetQuery(shape);
        int count;
        while ((count = _world.OverlapShape(query, new JoltPlace(position, rotation), mask, IdOf(exclude), _found)) > _found.Length)
            _found = new ulong[count * 2];
        return Collect(count, results);
    }

    public override int IntersectPoint(Vector3 point, List<CollisionObject3D> results, uint mask, BodyRecord3D? exclude)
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
    // Character queries
    // ------------------------------------------------------------------------------------------------------------

    public override bool CastBody(BodyRecord3D record, Vector3 position, Quaternion rotation, Vector3 motion, out BodyCastHit3D hit)
    {
        hit = default;
        if (record.Jolt is not { Shape: { } shape } body ||
            !_world.CastShape(shape, new JoltPlace(position, rotation), motion, record.Mask, body.Id, out var result) ||
            _records[result.UserData] is not { } other)
            return false;
        hit.Fraction = result.Fraction;
        hit.Point = result.Position;
        hit.Normal = result.Normal;
        hit.Collider = other.Node;
        return true;
    }

    public override int RecoverBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, Span<CharacterContact3D> contacts,
        out bool pushed)
    {
        pushed = false;
        if (record.Jolt is not { Shape: { } shape } body)
            return 0;
        var count = Math.Min(_hits.Length, _world.CollideShape(shape, new JoltPlace(position, rotation), margin * 2f, record.Mask, body.Id, _hits));
        var found = 0;
        var moved = Vector3.Zero;
        for (var i = 0; i < count; i++)
        {
            ref readonly var hit = ref _hits[i];
            if (hit.Normal == Vector3.Zero || _records[hit.UserData] is not { } other)
                continue;
            // What the hits before this one already moved the body counts, so two floors push it up once.
            var push = hit.Depth + margin - Vector3.Dot(moved, hit.Normal);
            if (push > 0f)
            {
                moved += hit.Normal * push;
                pushed = true;
            }

            if (found < contacts.Length)
                contacts[found++] = new CharacterContact3D { Normal = hit.Normal, Point = hit.Position, Collider = other.Node };
        }

        position += moved;
        return found;
    }

    public override bool SettleBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, BodyRecord3D other, float maxGap)
    {
        if (record.Jolt is not { Shape: { } shape } body || other.Jolt is not { } target)
            return false;
        var count = Math.Min(_hits.Length, _world.CollideShape(shape, new JoltPlace(position, rotation), margin + maxGap, record.Mask, body.Id, _hits));
        for (var i = 0; i < count; i++)
        {
            ref readonly var hit = ref _hits[i]; // the closest first
            if (hit.Body != target.Id)
                continue;
            if (-hit.Depth <= margin || hit.Normal == Vector3.Zero)
                return false;
            position -= hit.Normal * (-hit.Depth - margin);
            return true;
        }

        return false;
    }

    public override void Dispose()
    {
        _world.Dispose();
        _empty.Dispose();
    }
}
