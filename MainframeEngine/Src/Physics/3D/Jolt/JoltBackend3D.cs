using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The Jolt simulation under a <see cref="PhysicsSpace3D"/>: bodies with their shapes, joints, the step, what touches what, and the queries (ADRs 0342,
/// 0343, 0348). <see cref="EntityBodies3D"/> decides what the bodies are and when they change. Poses and velocities are copied out once after each step,
/// for the bodies that were awake, so reading them calls nothing; a change goes to Jolt and into the copy.
/// </summary>
/// <remarks>
/// A body is named by its slot, without an object of its own. All calls come from the main thread, between steps, except that the queries that only read
/// may run on several threads at once. Nothing here allocates in steady state.
/// </remarks>
internal sealed class JoltBackend3D : IDisposable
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
    private State[] _states = new State[256];
    private uint[] _bodies = new uint[256]; // Jolt's ids, by slot
    private Entity[] _entities = new Entity[256]; // whose body it is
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
    private long _logNextAt;
    private const int StepsBetweenLogs = 600;

    public JoltBackend3D(PhysicsSettings3D settings)
    {
        _settings = settings;
        _world = new JoltWorld(new JoltWorldDesc
        {
            Gravity = settings.Gravity,
            VelocitySteps = (uint)settings.VelocitySteps,
            PositionSteps = (uint)settings.PositionSteps,
            MaxBodies = (uint)settings.MaxBodies,
            MaxBodyPairs = (uint)settings.MaxContacts * 2, // bodies whose boxes meet, which is more than touch
            MaxContacts = (uint)settings.MaxContacts,
            TempBytes = (8u << 20) + (uint)settings.MaxContacts * 1024, // each step makes room there for all contacts there may be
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

    /// <summary>The entity whose body is in <paramref name="slot"/>; null when there is none.</summary>
    public Entity EntityOf(int slot) => _entities[slot];

    /// <summary>Jolt's id of the body in <paramref name="slot"/>.</summary>
    public uint BodyOf(int slot) => _bodies[slot];

    /// <summary>Whether <paramref name="slot"/> holds the body of <paramref name="entity"/>.</summary>
    public bool IsBodyOf(int slot, Entity entity) => (uint)slot < (uint)_slots && _entities[slot] == entity;

    /// <summary>The slots there are now, for loops over <see cref="EntityOf"/>.</summary>
    public int SlotCount => _slots;

    /// <summary>The slots that were awake after the last step.</summary>
    public ReadOnlySpan<int> AwakeSlots => _awakeSlots.AsSpan(0, _awakeCount);

    /// <summary>The slots that the last step put to sleep.</summary>
    public ReadOnlySpan<int> AsleepSlots => _asleepSlots.AsSpan(0, _asleepCount);

    /// <summary>A slot for a body that <see cref="AddBodies"/> makes later.</summary>
    public int TakeSlot(Entity entity)
    {
        if (!_free.TryPop(out var slot))
            slot = _slots++;
        if (slot == _entities.Length)
        {
            Array.Resize(ref _states, slot * 2);
            Array.Resize(ref _bodies, slot * 2);
            Array.Resize(ref _entities, slot * 2);
        }

        _entities[slot] = entity;
        _bodies[slot] = MfJolt.NoBody;
        return slot;
    }

    public int MaxBodies => _settings.MaxBodies;

    /// <summary>How many more bodies there is room for.</summary>
    public int Room => _settings.MaxBodies - _world.BodyCount;

    /// <summary>Gives a slot back whose body was not made.</summary>
    public void GiveBack(int slot)
    {
        _entities[slot] = Entity.Null;
        _free.Push(slot);
    }

    /// <summary>Makes the bodies in one batch, of at most <see cref="Room"/>. <see cref="JoltBodyDesc.UserData"/> is the slot each goes to.</summary>
    public void AddBodies(ReadOnlySpan<JoltBodyDesc> bodies)
    {
        if (_ids.Length < bodies.Length)
            _ids = new uint[bodies.Length * 2];
        try
        {
            _world.Add(bodies, _ids);
        }
        catch (ArgumentException) when (bodies.Length > 1)
        {
            foreach (var body in bodies) // one of them is bad: the others are not
                AddBodies(new ReadOnlySpan<JoltBodyDesc>(in body));
            return;
        }
        catch (ArgumentException e)
        {
            Log.Error($"[Physics] {_entities[bodies[0].UserData]} has no body: {e.Message}");
            _ids[0] = MfJolt.NoBody;
        }

        for (var i = 0; i < bodies.Length; i++)
        {
            ref readonly var body = ref bodies[i];
            _bodies[body.UserData] = _ids[i];
            _states[body.UserData] = new State
            {
                Position = body.Position,
                Rotation = body.Rotation,
                Linear = body.LinearVelocity,
                Angular = body.AngularVelocity,
                AwakeAt = body.Motion == JoltMotion.Static ? -1 : _step,
                Layer = body.Layer,
                Motion = body.Motion,
            };
        }

        _added += bodies.Length;
    }

    /// <summary>Removes the body; what rests on it wakes. The slot is free again.</summary>
    public void RemoveBody(int slot)
    {
        _world.WakeNeighbours(_bodies[slot]);
        _world.Remove(new ReadOnlySpan<uint>(in _bodies[slot]));
        _bodies[slot] = MfJolt.NoBody;
        _entities[slot] = Entity.Null;
        _free.Push(slot);
    }

    /// <summary>Where the body is, and its velocities, as of the last step or change.</summary>
    public void Read(int slot, out Vector3 position, out Quaternion rotation, out Vector3 linear, out Vector3 angular)
    {
        ref readonly var state = ref _states[slot];
        (position, rotation, linear, angular) = (state.Position, state.Rotation, state.Linear, state.Angular);
    }

    public bool IsAwake(int slot) => _states[slot].AwakeAt == _step;

    /// <summary>Moves the body there at once and wakes it, or what rests on it when nothing moves it.</summary>
    public void SetPose(int slot, Vector3 position, Quaternion rotation, bool isStatic)
    {
        ref var state = ref _states[slot];
        if (isStatic)
            _world.WakeNeighbours(_bodies[slot]);
        state.Position = position;
        state.Rotation = rotation;
        _world.SetPlace(_bodies[slot], new JoltPlace(position, rotation));
        if (isStatic)
            return;
        _world.Wake(_bodies[slot]);
        state.AwakeAt = _step;
    }

    /// <summary>Adds <paramref name="by"/> to where every body is known to be. Follow it with <see cref="Refine"/> and <see cref="WritePlaces"/>.</summary>
    public void ShiftPlaces(Vector3 by)
    {
        for (var slot = 0; slot < _slots; slot++)
            _states[slot].Position += by;
    }

    /// <summary>
    /// A better number for where the body is, after a move of the origin by <paramref name="by"/>. One that is further off than the rounding of that move
    /// and of the place it had before is another place, and does not count.
    /// </summary>
    public void Refine(int slot, Vector3 position, Vector3 by)
    {
        ref var state = ref _states[slot];
        var within = 1e-5f + 2.5e-7f * ((state.Position - by).Length() + by.Length());
        if (Vector3.DistanceSquared(state.Position, position) <= within * within)
            state.Position = position;
    }

    /// <summary>Tells the simulation where all bodies are, and wakes none.</summary>
    public void WritePlaces()
    {
        for (var slot = 0; slot < _slots; slot++)
        {
            if (_bodies[slot] != MfJolt.NoBody)
                _world.SetPlace(_bodies[slot], new JoltPlace(_states[slot].Position, _states[slot].Rotation));
        }

        _world.Optimize(); // the search tree still spans where they were
        _added = 0;
    }

    public void SetVelocity(int slot, Vector3 linear, Vector3 angular)
    {
        ref var state = ref _states[slot];
        if (state.Linear == linear && state.Angular == angular)
            return;
        state.Linear = linear;
        state.Angular = angular;
        _world.SetVelocity(_bodies[slot], linear, angular);
        if (linear != Vector3.Zero || angular != Vector3.Zero)
            state.AwakeAt = _step;
    }

    /// <summary>A new shape; follow it with <see cref="SetProperties(int, in Body3D, float)"/>, which gives it the mass.</summary>
    public void SetShape(int slot, JoltShape? shape)
    {
        _world.WakeNeighbours(_bodies[slot]);
        _world.SetShape(_bodies[slot], shape ?? _empty);
        _world.WakeNeighbours(_bodies[slot]);
    }

    public void SetFilter(int slot, uint layer, uint mask, uint group)
    {
        _world.WakeNeighbours(_bodies[slot]);
        _world.SetFilter(_bodies[slot], layer, mask, group);
        _states[slot].Layer = layer;
    }

    /// <summary>The bodies that the one in <paramref name="slot"/> passes through, by their slots, instead of those before. Tell the others the same.</summary>
    public void SetExcluded(int slot, ReadOnlySpan<int> others)
    {
        if (_ids.Length < others.Length)
            _ids = new uint[others.Length * 2];
        for (var i = 0; i < others.Length; i++)
            _ids[i] = _bodies[others[i]];
        _world.SetExcluded(_bodies[slot], _ids.AsSpan(0, others.Length));
    }

    // Jolt takes c · Δt off a velocity in a step; this c leaves e^(−d·Δt) of it, as damping does at any step rate.
    private static float Damping(float perSecond, float delta) => (1f - MathF.Exp(-perSecond * delta)) / delta;

    public void SetProperties(int slot, in Body3D body, float delta) => _world.Set(_bodies[slot], new JoltBodySettings
    {
        Flags = FlagsOf(body),
        LockedAxes = body.LockedAxes,
        Mass = body.Mass,
        Friction = body.Friction,
        Restitution = body.Bounce,
        LinearDamping = Damping(body.LinearDamping, delta),
        AngularDamping = Damping(body.AngularDamping, delta),
        GravityFactor = body.GravityScale,
    });

    /// <summary>What <see cref="AddBodies"/> needs to know of a body.</summary>
    public JoltBodyDesc Describe(int slot, in Body3D body, JoltMotion motion, JoltShape? shape, float delta) => new()
    {
        Shape = (shape ?? _empty).Pointer,
        UserData = (ulong)slot,
        Layer = body.Layer,
        Mask = body.Mask,
        Motion = motion,
        Flags = FlagsOf(body),
        Mass = shape is null && body.Mass <= 0f ? 1f : body.Mass,
        Friction = body.Friction,
        Restitution = body.Bounce,
        LinearDamping = Damping(body.LinearDamping, delta),
        AngularDamping = Damping(body.AngularDamping, delta),
        GravityFactor = body.GravityScale,
        LockedAxes = body.LockedAxes,
        Group = body.Group,
    };

    private JoltBodyFlags FlagsOf(in Body3D body) =>
        (body.CanSleep && _settings.AllowDeactivation ? JoltBodyFlags.CanSleep : JoltBodyFlags.None) |
        (body.Continuous && body.Mode == BodyMode.Dynamic ? JoltBodyFlags.Continuous : JoltBodyFlags.None) |
        (body.ReportsContacts ? JoltBodyFlags.ReportsTouch : JoltBodyFlags.None);

    /// <summary>Joins two bodies until <see cref="RemoveJoint(nint)"/>, which comes before either of them goes. Throws <see cref="ArgumentException"/> for degenerate data.</summary>
    public nint AddJoint(in JoltJointDesc joint) => _world.AddJoint(joint);

    /// <summary>As <see cref="AddJoint"/>, for <see cref="SetPull(nint, in JointPull3D)"/>.</summary>
    public nint AddPull(uint body1, uint body2) => _world.AddPull(body1, body2);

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

    public void RemoveJoint(nint joint) => _world.RemoveJoint(joint);

    public void Wake(int slot)
    {
        _world.Wake(_bodies[slot]);
        _states[slot].AwakeAt = _step;
    }

    /// <summary>Wakes the body and what is within 5 cm of it.</summary>
    public void WakeNeighbours(int slot) => _world.WakeNeighbours(_bodies[slot]);

    /// <summary>The slots of the bodies that touch a body with <see cref="JoltBodyFlags.ReportsTouch"/> (one may come twice). Returns how many, which can be more than fit.</summary>
    public int ReadTouching(int slot, Span<JoltTouch> found) => _world.ReadTouching(_bodies[slot], found);

    /// <summary>The slots of the bodies on a layer of <paramref name="mask"/> that overlap <paramref name="shape"/>. Returns how many, which can be more than fit.</summary>
    public int ReadOverlapping(JoltShape shape, Vector3 position, Quaternion rotation, uint mask, Span<ulong> found) =>
        _world.OverlapShape(shape, new JoltPlace(position, rotation), mask, MfJolt.NoBody, found);

    public void AddForce(int slot, Vector3 force, Vector3? position)
    {
        _world.AddForce(_bodies[slot], force, position);
        _states[slot].AwakeAt = _step;
    }

    public void AddImpulse(int slot, Vector3 impulse, Vector3? position)
    {
        _world.AddImpulse(_bodies[slot], impulse, position);
        var pose = default(JoltPose);
        _world.ReadPoses(new ReadOnlySpan<uint>(in _bodies[slot]), new Span<JoltPose>(ref pose));
        ref var state = ref _states[slot];
        state.Linear = pose.LinearVelocity;
        state.Angular = pose.AngularVelocity;
        state.AwakeAt = _step;
    }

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
        var problems = _world.Step(delta, _settings.SubstepCount, workers);
        if (problems != JoltStepProblems.None && _step >= _logNextAt)
        {
            _logNextAt = _step + StepsBetweenLogs;
            Log.Error($"[Physics] Too many bodies touch each other ({problems}); some contacts were ignored, so bodies may pass through others. Raise PhysicsSettings3D.MaxContacts ({_settings.MaxContacts}).");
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

    // ------------------------------------------------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------------------------------------------------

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

        hit = new RayHit3D(EntityOf((int)result.UserData), result.Position, result.Normal, result.Fraction);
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

        hit = new ShapeCastHit3D(EntityOf((int)result.UserData), result.Position, result.Fraction > 0f ? result.Normal : Vector3.Zero, result.Fraction);
        return true;
    }

    /// <summary>Adds the entities whose bodies overlap the shape.</summary>
    public int IntersectShape(Shape3D shape, Vector3 position, Quaternion rotation, List<Entity> results, uint mask)
    {
        var query = JoltShapes.GetQuery(shape);
        int count;
        while ((count = _world.OverlapShape(query, new JoltPlace(position, rotation), mask, MfJolt.NoBody, _found)) > _found.Length)
            _found = new ulong[count * 2];
        return Collect(count, results);
    }

    /// <summary>The entities whose bodies contain <paramref name="point"/>.</summary>
    public int IntersectPoint(Vector3 point, List<Entity> results, uint mask)
    {
        int count;
        while ((count = _world.OverlapPoint(point, mask, MfJolt.NoBody, _found)) > _found.Length)
            _found = new ulong[count * 2];
        return Collect(count, results);
    }

    private int Collect(int count, List<Entity> results)
    {
        var added = 0;
        foreach (var slot in _found.AsSpan(0, count))
        {
            if (_entities[slot] == Entity.Null)
                continue;
            results.Add(_entities[slot]);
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
    public Vector3 Displacement(int slot, Vector3 point, float delta)
    {
        ref readonly var state = ref _states[slot];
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
