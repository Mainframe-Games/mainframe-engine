using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>
/// Bodies of entities (ADR 0348): named by their slot, without an object of their own. <see cref="EntityBodies3D"/> decides what they are and
/// when they change.
/// </content>
internal sealed partial class JoltBackend3D
{
    /// <summary>The entity whose body is in <paramref name="slot"/>; null for a record's or none.</summary>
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
        var slot = TakeSlot();
        _entities[slot] = entity;
        _bodies[slot] = MfJolt.NoBody;
        return slot;
    }

    /// <summary>Makes the bodies in one batch. <see cref="JoltBodyDesc.UserData"/> is the slot each goes to.</summary>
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

    public void RemoveJoint(nint joint) => _world.RemoveJoint(joint);

    public void Wake(int slot)
    {
        _world.Wake(_bodies[slot]);
        _states[slot].AwakeAt = _step;
    }

    /// <summary>Wakes the body and what is within 5 cm of it.</summary>
    public void WakeNeighbours(int slot) => _world.WakeNeighbours(_bodies[slot]);

    /// <summary>The slots of the bodies that touch a body with <see cref="JoltBodyFlags.ReportsTouch"/> (one may come twice). Returns how many, which can be more than fit.</summary>
    public int ReadTouching(int slot, Span<ulong> found) => _world.ReadTouching(_bodies[slot], found);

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
}
