using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="Body3D"/>s of a world in a <see cref="PhysicsSpace3D"/> (ADR 0348). <see cref="Push"/> gives the simulation what the game
/// changed, going only over chunks somebody wrote; <see cref="WriteBack"/> gives the components what the step moved, going only over
/// bodies that were awake.
/// </summary>
internal sealed unsafe partial class EntityBodies3D : IJobChunk
{
    private const int RowsPerSlice = 256;
    private const int BodiesForJobs = 1024; // fewer are written before a sleeping worker would have started
    private const int KeptCompounds = 1024;

    private static readonly ProfilerMarker PushMarker = new("Entity bodies push", ProfilerCategory.Physics);
    private static readonly ProfilerMarker WriteMarker = new("Entity bodies write back", ProfilerCategory.Physics);

    private readonly World _world;
    private readonly PhysicsSpace3D _space;
    private readonly JoltBackend3D _backend;
    private readonly Query _query;
    private readonly Dictionary<(JoltShape Shape, Vector3 Offset, Quaternion Rotation), JoltShape> _compounds = [];
    private Given[] _given = new Given[256]; // by slot
    private JoltBodyDesc[] _new = new JoltBodyDesc[64];
    private int _newCount;
    private List<int> _driven = []; // kinematic bodies that the last step took to a new transform
    private List<int> _wereDriven = [];
    private int _count;
    private long _step;
    private ulong _lastRun;
    private ulong _tick;
    private float _delta;
    private bool _loggedShape;
    private bool _isFull; // some entities have no body, as there was no room for it
    private uint _takenBackAt; // World.StructureVersion then
    private bool _hasSkipped;
    private readonly EntityRagdolls3D _ragdolls;
    private readonly EntityJoints3D _joints;

    /// <summary>What the simulation was last told of a body.</summary>
    private struct Given
    {
        public Body3D Body;
        public Collider3D Collider;
        public Vector3 Scale;
        public JoltShape? Shape; // null when it cannot be used
        public bool Attached;
        public bool Character;
        public long DrivenAt;
        public EntityRagdolls3D.Part? Part;
        public List<EntityJoints3D.Held>? Joints; // that hold it now
    }

    public EntityBodies3D(World world, PhysicsSpace3D space)
    {
        _world = world;
        _space = space;
        _backend = space.Backend;
        _query = world.Query<Body3D, Collider3D, LocalTransform>();
        _triggers = world.Query<Trigger3D, Collider3D, LocalTransform>();
        _characters = world.QueryBuilder().With<Character3D>().With<BodyVelocity3D>().With<Body3D>().With<Collider3D>().With<LocalTransform>().Without<Parent>().Build();
        _characterJob = new CharacterJob(this);
        _ragdolls = new EntityRagdolls3D(world, space);
        _joints = new EntityJoints3D(world, space, this);
        world.AdvanceChangeTick(); // the tick before the first step is one that something can be newer than
    }

    /// <summary>The bodies of entities in the space.</summary>
    public int Count => _count;

    /// <summary>The <see cref="BodyJoint3D"/>s of the world.</summary>
    public EntityJoints3D Joints => _joints;

    /// <summary>The joints that hold the body in <paramref name="slot"/>.</summary>
    internal List<EntityJoints3D.Held> JointsOf(int slot) => _given[slot].Joints ??= [];

    /// <summary>Whether a world has any, or a trigger: cheap enough to ask at every step.</summary>
    public static bool AnyIn(World world)
    {
        foreach (var chunk in world.Query<Body3D, Collider3D, LocalTransform>())
            return chunk.Count > 0;
        foreach (var chunk in world.Query<Trigger3D, Collider3D, LocalTransform>())
            return chunk.Count > 0;
        return false;
    }

    /// <summary>Jolt's id of an entity's body; <see cref="MfJolt.NoBody"/> when it has none.</summary>
    public uint BodyOf(Entity entity) => TryFind(entity, out var slot) ? _backend.BodyOf(slot) : MfJolt.NoBody;

    internal bool TryFind(Entity entity, out int slot)
    {
        slot = _world.TryGet<Body3D>(entity, out var body) ? body.Slot - 1 : -1;
        return slot >= 0 && _backend.IsBodyOf(slot, entity);
    }

    /// <summary>A number that changes when a wall is moved, or gets another shape, surface or layer; 0 for what is no wall. Walls are static bodies, and kinematic ones, such as doors, but no characters.</summary>
    internal int HashOfWall(Entity entity, out bool isStatic)
    {
        isStatic = false;
        if (!TryFind(entity, out var slot) || _given[slot] is not { Body.Mode: not BodyMode.Dynamic, Character: false, Shape: { } shape })
            return 0;
        isStatic = _given[slot].Body.Mode == BodyMode.Static;
        _backend.Read(slot, out var position, out var rotation, out _, out _);
        if (!isStatic) // a small move of a door changes little
            (position, rotation) = (Round(position * 10f), new Quaternion(MathF.Round(rotation.X * 20f), MathF.Round(rotation.Y * 20f), MathF.Round(rotation.Z * 20f), 0f));
        var surface = _world.TryGet<SoundReflection>(entity, out var own) ? own : new SoundReflection();
        return HashCode.Combine(entity, RuntimeHelpers.GetHashCode(shape), position, rotation, surface.Low, surface.Middle, surface.High, HashCode.Combine(surface.Scattering, _given[slot].Body.Layer));
    }

    private static Vector3 Round(Vector3 v) => new(MathF.Round(v.X), MathF.Round(v.Y), MathF.Round(v.Z));

    /// <summary>The shape of a wall, and where that is as the physics has it.</summary>
    internal bool TryGetWall(Entity entity, [NotNullWhen(true)] out Shape3D? shape, out Transform3D place, out SoundReflection surface, out uint layer, out bool isStatic)
    {
        (shape, place, surface, layer, isStatic) = (null, default, default, 0, false);
        if (!TryFind(entity, out var slot) || _given[slot] is not { Body.Mode: not BodyMode.Dynamic, Character: false, Shape: not null } given || given.Collider.Shape.Value is not { } own)
            return false;
        _backend.Read(slot, out var position, out var rotation, out _, out _);
        shape = own;
        layer = given.Body.Layer;
        isStatic = given.Body.Mode == BodyMode.Static;
        place = GlobalTransform.From(new LocalTransform(position, rotation) { Scale = given.Scale }).ToTransform3D() *
            GlobalTransform.From(new LocalTransform(given.Collider.Offset, given.Collider.Rotation)).ToTransform3D();
        surface = _world.TryGet<SoundReflection>(entity, out var reflection) ? reflection : new SoundReflection();
        return true;
    }

    public bool ApplyImpulse(Entity entity, Vector3 impulse, Vector3? position)
    {
        if (!TryFind(entity, out var slot) || !IsSimulated(slot))
            return false;
        // What the game wrote since the step counts first: the impulse adds to it.
        var has = _world.Has<BodyVelocity3D>(entity);
        if (has)
        {
            ref readonly var velocity = ref _world.Read<BodyVelocity3D>(entity);
            _backend.SetVelocity(slot, velocity.Linear, velocity.Angular);
        }

        _backend.AddImpulse(slot, impulse, position);
        if (!has)
            return true;
        ref var after = ref _world.Get<BodyVelocity3D>(entity);
        _backend.Read(slot, out _, out _, out after.Linear, out after.Angular);
        after.Sleeping = false;
        return true;
    }

    public bool ApplyForce(Entity entity, Vector3 force, Vector3? position)
    {
        if (!TryFind(entity, out var slot) || !IsSimulated(slot))
            return false;
        _backend.AddForce(slot, force, position);
        return true;
    }

    internal bool IsSimulated(int slot) => MotionOf(_given[slot].Body.Mode, _given[slot].Attached || _given[slot].Character) == JoltMotion.Dynamic;

    // One that is attached, or moves as a character, is not simulated whatever its mode.
    private static JoltMotion MotionOf(BodyMode mode, bool led) => mode switch
    {
        BodyMode.Static => JoltMotion.Static,
        BodyMode.Dynamic when !led => JoltMotion.Dynamic,
        _ => JoltMotion.Kinematic,
    };

    // ------------------------------------------------------------------------------------------------------------
    // Before the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>New bodies, those that are gone, and what the game changed about the others since the last step.</summary>
    public void Push(float delta)
    {
        using var scope = PushMarker.Auto();
        _step++;
        (_driven, _wereDriven) = (_wereDriven, _driven);
        _driven.Clear();
        var all = delta != _delta && _delta != 0f; // damping depends on it
        _delta = delta;

        _ragdolls.Follow();
        var retry = _isFull && _backend.Room > 0;
        _hasSkipped = false;
        var rows = 0;
        var bodiesChanged = false;
        foreach (var chunk in _query)
        {
            rows += chunk.Count;
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform>();
            var changes = Changes.None;
            if (chunk.HasChanged<Body3D>(_lastRun))
            {
                changes |= Changes.Settings;
                bodiesChanged = true;
            }

            if (chunk.HasChanged<Collider3D>(_lastRun))
                changes |= Changes.Shape;
            if (attached ? chunk.HasChanged<GlobalTransform>(_lastRun) : chunk.HasChanged<LocalTransform>(_lastRun))
                changes |= Changes.Place;
            if (chunk.Has<WorldCell>() && chunk.HasChanged<WorldCell>(_lastRun))
                changes |= Changes.Place;
            if (chunk.Has<BodyVelocity3D>() && chunk.HasChanged<BodyVelocity3D>(_lastRun))
                changes |= Changes.Velocity;
            if (retry)
                changes |= Changes.Settings; // looks for those without a body
            if (changes != Changes.None || all)
                PushChunk(chunk, changes, attached, all);
        }

        AddNew(ref rows, retry);

        // Every row has a body of its own now, so the rest are of entities that are gone. In a full space some rows have none: then it looks only when
        // something may have gone, not each step.
        if (rows != _count && (!_isFull || bodiesChanged || _world.StructureVersion != _takenBackAt))
        {
            TakeBack();
            _takenBackAt = _world.StructureVersion;
        }

        foreach (var slot in _wereDriven)
            Stop(slot);
        _ragdolls.Join();
        _joints.Join();
        MoveCharacters();
    }

    // As many of the new bodies as there is room for. The entities of the others are asked again once there is some.
    private void AddNew(ref int rows, bool wasRetried)
    {
        var added = _new.AsSpan(0, _newCount);
        _newCount = 0;
        if (added.Length > _backend.Room)
            TakeBack(); // first the room of those that are gone
        var fits = Math.Min(added.Length, _backend.Room);
        if (fits > 0)
            _backend.AddBodies(added[..fits]);
        var left = added[fits..];
        foreach (ref readonly var body in left)
        {
            var slot = (int)body.UserData;
            _world.Get<Body3D>(_backend.EntityOf(slot)).Slot = 0;
            _reportingChanged |= _given[slot].Body.ReportsContacts;
            _given[slot] = default;
            _count--;
            _backend.GiveBack(slot);
        }

        rows -= left.Length;
        if (left.Length > 0 && !_isFull)
            Log.Error($"[Physics] The 3D space is full: {left.Length} of the new bodies are left out until others go. Raise PhysicsSettings3D.MaxBodies ({_backend.MaxBodies}).");
        if (wasRetried || left.Length > 0)
            _isFull = left.Length > 0 || _hasSkipped;
    }

    [Flags]
    private enum Changes
    {
        None = 0,
        Settings = 1,
        Shape = 2,
        Place = 4,
        Velocity = 8,
    }

    private void PushChunk(in ChunkView chunk, Changes changes, bool attached, bool all)
    {
        var entities = chunk.Entities;
        var bodies = chunk.ReadColumn<Body3D>();
        var colliders = chunk.ReadColumn<Collider3D>();
        var moves = chunk.Has<BodyVelocity3D>();
        var character = moves && !attached && chunk.Has<Character3D>();
        if ((changes & Changes.Settings) != 0)
            BuildAhead(chunk, attached);
        for (var row = 0; row < bodies.Length; row++)
        {
            ref readonly var body = ref bodies[row];
            var slot = body.Slot - 1;
            var known = slot >= 0 && _backend.IsBodyOf(slot, entities[row]); // a copy of an entity comes with the original's slot
            if (known && (_given[slot].Attached != attached || _given[slot].Character != character || _given[slot].Body.Mode != body.Mode))
            {
                Remove(slot);
                known = false;
            }

            if (!known)
            {
                if (attached && chunk.ReadColumn<GlobalTransform>()[row] == default)
                    continue; // spawned since the last propagation: nobody knows yet where it is
                if (_isFull && _newCount >= _backend.Room)
                {
                    _hasSkipped = true;
                    continue;
                }

                Create(chunk, row, attached, character);
                continue;
            }

            ref var given = ref _given[slot];
            var settings = all;
            if ((changes & Changes.Settings) != 0 && !Same(given.Body, body))
            {
                if (given.Body.Layer != body.Layer || given.Body.Mask != body.Mask || given.Body.Group != body.Group)
                    _backend.SetFilter(slot, body.Layer, body.Mask, body.Group);
                if (given.Body.ReportsContacts != body.ReportsContacts)
                {
                    _reportingChanged = true;
                    _backend.WakeNeighbours(slot); // touches are noticed in a step, and what sleeps takes part in none
                }

                given.Body = body;
                settings = true;
            }

            var place = default(Place);
            if ((changes & (Changes.Shape | Changes.Place)) != 0)
            {
                place = PlaceOf(chunk, row, attached);
                var written = (changes & Changes.Shape) != 0; // also when its resource changed
                if (written && (!Same(given.Collider, colliders[row]) || ResourceChanged(given.Collider)) || !Near(given.Scale, place.Scale, 1e-5f))
                {
                    given.Collider = colliders[row];
                    given.Scale = place.Scale;
                    given.Shape = ShapeOf(entities[row], colliders[row], place.Scale, IsSimulated(slot) || character);
                    _backend.SetShape(slot, given.Shape);
                    settings = true;
                }
            }

            if (settings)
                _backend.SetProperties(slot, body, _delta);
            if ((changes & (Changes.Place | Changes.Velocity)) == 0)
                continue;
            _backend.Read(slot, out var position, out var rotation, out _, out _);
            var moved = (changes & Changes.Place) != 0 &&
                !(Near(position, place.Position, 1e-5f + 1e-6f * place.Position.Length()) && RotationsEqual(rotation, place.Rotation));
            switch (MotionOf(body.Mode, attached || character))
            {
                case JoltMotion.Kinematic when character: // moves by its velocity; a new place is a jump there
                    if (moved && !Near(position, place.Position, 1e-5f + 1e-6f * place.Position.Length()))
                        _backend.SetPose(slot, place.Position, rotation, isStatic: false);
                    break;
                case JoltMotion.Kinematic when moved:
                    Drive(chunk, row, slot, position, rotation, place, attached);
                    break;
                case JoltMotion.Kinematic when moves && !attached:
                    if (given.DrivenAt != _step - 1) // Stop does it for those that were
                        TakeVelocity(chunk, row, slot);
                    break;
                case JoltMotion.Dynamic:
                    if (moved)
                    {
                        _backend.SetPose(slot, place.Position, place.Rotation, isStatic: false);
                        if (moves)
                            chunk.Column<BodyVelocity3D>()[row].Moved = false;
                    }

                    if (moves)
                        TakeVelocity(chunk, row, slot);
                    break;
                case JoltMotion.Static when moved:
                    _backend.SetPose(slot, place.Position, place.Rotation, isStatic: true);
                    break;
            }
        }
    }

    // The large meshes and height fields of new bodies are made side by side on the job workers (ADR 0346); Create waits for each in turn.
    private void BuildAhead(in ChunkView chunk, bool attached)
    {
        var bodies = chunk.ReadColumn<Body3D>();
        var colliders = chunk.ReadColumn<Collider3D>();
        for (var row = 0; row < bodies.Length; row++)
            if (bodies[row].Slot == 0 && colliders[row].Shape.Value is { } shape && JoltShapes.IsLarge(shape))
                JoltShapes.BuildAhead(shape, LinearOf(colliders[row], PlaceOf(chunk, row, attached).Scale));
    }

    private void TakeVelocity(in ChunkView chunk, int row, int slot)
    {
        ref readonly var velocity = ref chunk.ReadColumn<BodyVelocity3D>()[row];
        _backend.SetVelocity(slot, velocity.Linear, velocity.Angular); // does nothing when it is what the last step left
    }

    /// <summary>Has a kinematic body arrive at its transform with the end of the step, so that what it meets is pushed and not passed through.</summary>
    private void Drive(in ChunkView chunk, int row, int slot, Vector3 position, Quaternion rotation, in Place to, bool attached)
    {
        var linear = (to.Position - position) / _delta;
        var angular = PhysicsSpace3D.AngularVelocityBetween(rotation, to.Rotation) / _delta;
        _backend.SetVelocity(slot, linear, angular);
        _given[slot].DrivenAt = _step;
        _driven.Add(slot);
        if (attached || !chunk.TryGetColumn<BodyVelocity3D>(out var velocities))
            return;
        ref var velocity = ref velocities[row];
        velocity.Back = position - to.Position;
        velocity.BackTurn = rotation;
        velocity.Moved = true;
    }

    /// <summary>A kinematic body that arrived and has nowhere else to go: what is in its velocity counts again.</summary>
    private void Stop(int slot)
    {
        var entity = _backend.EntityOf(slot);
        if (entity == Entity.Null || _given[slot].DrivenAt == _step || IsSimulated(slot))
            return;
        if (_given[slot].Attached || !_world.Has<BodyVelocity3D>(entity))
        {
            _backend.SetVelocity(slot, Vector3.Zero, Vector3.Zero);
            return;
        }

        ref var velocity = ref _world.Get<BodyVelocity3D>(entity);
        velocity.Moved = false;
        _backend.SetVelocity(slot, velocity.Linear, velocity.Angular);
    }

    private void Create(in ChunkView chunk, int row, bool attached, bool character)
    {
        var entity = chunk.Entities[row];
        var slot = _backend.TakeSlot(entity);
        if (slot >= _given.Length)
            Array.Resize(ref _given, Math.Max(slot + 1, _given.Length * 2));
        ref var body = ref chunk.Column<Body3D>()[row];
        body.Slot = slot + 1;
        var place = PlaceOf(chunk, row, attached);
        var collider = chunk.ReadColumn<Collider3D>()[row];
        var motion = MotionOf(body.Mode, attached || character);
        var shape = ShapeOf(entity, collider, place.Scale, motion == JoltMotion.Dynamic || character);
        _given[slot] = new Given { Body = body, Collider = collider, Scale = place.Scale, Shape = shape, Attached = attached, Character = character, DrivenAt = -1 };
        _count++;
        _reportingChanged |= body.ReportsContacts;

        var desc = _backend.Describe(slot, body, motion, shape, _delta);
        desc.Position = place.Position;
        desc.Rotation = place.Rotation;
        if (motion != JoltMotion.Static && !attached && !character && chunk.TryGetColumn<BodyVelocity3D>(out var velocities))
        {
            ref var velocity = ref velocities[row];
            velocity.Moved = false;
            (desc.LinearVelocity, desc.AngularVelocity) = (velocity.Linear, velocity.Angular);
        }

        if (_newCount == _new.Length)
            Array.Resize(ref _new, _newCount * 2);
        _new[_newCount++] = desc;
    }

    private void Remove(int slot)
    {
        _reportingChanged |= _given[slot].Body.ReportsContacts;
        if (_given[slot].Part is { } part)
            _ragdolls.OnBodyRemoved(part, slot);
        if (_given[slot].Joints is { Count: > 0 })
            _joints.OnBodyRemoved(slot);
        _backend.RemoveBody(slot);
        _given[slot] = default;
        _count--;
    }

    /// <summary>The bone that the body in <paramref name="slot"/> is of, which is told before it goes.</summary>
    internal void SetPart(int slot, EntityRagdolls3D.Part part) => _given[slot].Part = part;

    private void TakeBack()
    {
        for (var slot = 0; slot < _backend.SlotCount; slot++)
        {
            var entity = _backend.EntityOf(slot);
            if (entity == Entity.Null)
                continue;
            if (!_world.IsAlive(entity) || !_world.Has<Collider3D>(entity) || !_world.Has<LocalTransform>(entity) ||
                !_world.TryGet<Body3D>(entity, out var body) || body.Slot != slot + 1)
                Remove(slot);
        }
    }

    /// <summary>Adds <paramref name="by"/> to where everything is in the simulation, whose <see cref="PhysicsSpace3D.Origin"/> has just moved by the opposite.</summary>
    public void MoveAll(Vector3 by)
    {
        _backend.ShiftPlaces(by);
        foreach (var chunk in _query)
        {
            // Bodies are put where their components have them, the resting ones that the simulation moves too: near the new origin that is more precise
            // than what it had from afar.
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform>();
            var bodies = chunk.ReadColumn<Body3D>();
            for (var row = 0; row < bodies.Length; row++)
            {
                if (_backend.IsBodyOf(bodies[row].Slot - 1, chunk.Entities[row]))
                    _backend.Refine(bodies[row].Slot - 1, PlaceOf(chunk, row, attached).Position, by);
            }
        }

        _backend.WritePlaces();
        foreach (var chunk in _characters)
        {
            foreach (ref var character in chunk.Column<Character3D>())
                character.State.FloorPoint += by;
        }

        _joints.MoveAll(by);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shapes and places
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Null for an entity whose shape cannot be used: its body touches nothing.</summary>
    private JoltShape? ShapeOf(Entity entity, in Collider3D collider, Vector3 scale, bool convex)
    {
        var problem = "";
        if (collider.Shape.Value is not { } shape)
        {
            problem = "its Collider3D has no shape";
        }
        else if (convex && shape.IsConcave)
        {
            problem = $"{shape.GetType().Name} is concave and only works on static or kinematic bodies";
        }
        else
        {
            try
            {
                var made = JoltShapes.Get(shape, LinearOf(collider, scale), out var rotation);
                return Placed(made, collider.Offset * scale, rotation);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                problem = $"{shape.GetType().Name} is invalid ({e.Message})";
            }
        }

        if (!_loggedShape)
            Log.Error($"[Physics] {entity} touches nothing: {problem}. Others like it are not reported.");
        _loggedShape = true;
        return null;
    }

    private static Basis LinearOf(in Collider3D collider, Vector3 scale) =>
        new Basis(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z) * Basis.FromQuaternion(collider.Rotation);

    private JoltShape Placed(JoltShape shape, Vector3 offset, Quaternion rotation)
    {
        if (rotation.IsIdentity && offset == Vector3.Zero)
            return shape;
        var key = (shape, offset, rotation);
        if (_compounds.TryGetValue(key, out var made))
            return made;
        if (_compounds.Count == KeptCompounds)
            _compounds.Clear(); // bodies hold what they use
        var part = new JoltPart { Shape = shape.Pointer, Position = offset, Rotation = rotation };
        made = JoltShape.Compound(new ReadOnlySpan<JoltPart>(in part));
        _compounds.Add(key, made);
        return made;
    }

    // Its Jolt shape went when a property was set (JoltShapes.Get makes a new one for the first body that asks).
    private static bool ResourceChanged(in Collider3D collider) => collider.Shape.Value is { JoltCache: null };

    private readonly record struct Place(Vector3 Position, Quaternion Rotation, Vector3 Scale);

    private Place PlaceOf(in ChunkView chunk, int row, bool attached)
    {
        var cell = EntityPlace.CellOffset(chunk, row, Origin);
        if (attached)
        {
            chunk.ReadColumn<GlobalTransform>()[row].ToTransform3D().Decompose(out var position, out var rotation, out var scale);
            return new Place(position + cell, rotation, scale);
        }

        ref readonly var local = ref chunk.ReadColumn<LocalTransform>()[row];
        return new Place(local.Translation + cell, Quaternion.Normalize(local.Rotation), local.Scale);
    }

    private WorldCell Origin => _space.Origin;

    private static bool RotationsEqual(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(a, b)) > 1f - 1e-9f;

    private static bool Near(Vector3 a, Vector3 b, float distance) => Vector3.DistanceSquared(a, b) <= distance * distance;

    private static bool Same<T>(in T a, in T b)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in b)));

    // ------------------------------------------------------------------------------------------------------------
    // After the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Writes the transforms and velocities of the bodies that the step moved.</summary>
    public void WriteBack()
    {
        using var scope = WriteMarker.Auto();
        _tick = _world.ChangeTick;
        var awake = _backend.AwakeSlots.Length;
        if (awake >= BodiesForJobs)
            Jobs.Shared.Schedule((awake + RowsPerSlice - 1) / RowsPerSlice, this, default, WriteMarker).Complete();
        else
            Write(_backend.AwakeSlots, awake: true);
        Write(_backend.AsleepSlots, awake: false);
        _ragdolls.Measure();
        _joints.Measure(_space.SubstepDelta);

        // What the game writes from here on is newer than all of this, and the propagation knows which chunks have moving bodies.
        _world.BodiesMovedSince = _tick - 1;
        _lastRun = _tick;
        _world.AdvanceChangeTick();
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var slots = _backend.AwakeSlots;
        var start = chunk * RowsPerSlice;
        Write(slots.Slice(start, Math.Min(RowsPerSlice, slots.Length - start)), awake: true);
    }

    private void Write(ReadOnlySpan<int> slots, bool awake)
    {
        foreach (var slot in slots)
        {
            var entity = _backend.EntityOf(slot);
            if (entity == Entity.Null || _given[slot].Attached || _given[slot].Character || _given[slot].DrivenAt == _step)
                continue; // a driven one is where the game put it
            var chunk = _world.Locate(entity, out var row);
            var archetype = chunk.Archetype;
            _backend.Read(slot, out var position, out var rotation, out var linear, out var angular);
            var cells = archetype.ColumnOf(ComponentType<WorldCell>.Id);
            position -= (cells < 0 ? default : ((WorldCell*)(chunk.Data + chunk.Offsets[cells]))[row]).RelativeTo(Origin);

            var column = archetype.ColumnOf(ComponentType<LocalTransform>.Id);
            ref var local = ref ((LocalTransform*)(chunk.Data + chunk.Offsets[column]))[row];
            var before = local;
            local.Translation = position;
            local.Rotation = rotation;
            chunk.Ticks[column] = _tick; // several threads may write this same number

            column = archetype.ColumnOf(ComponentType<BodyVelocity3D>.Id);
            if (column < 0)
                continue;
            ref var velocity = ref ((BodyVelocity3D*)(chunk.Data + chunk.Offsets[column]))[row];
            if (IsSimulated(slot))
                (velocity.Linear, velocity.Angular) = (linear, angular);
            velocity.Back = before.Translation - position;
            velocity.BackTurn = before.Rotation;
            velocity.Moved = awake; // asleep, it stays where it is: no step comes that would end the movement
            velocity.Sleeping = !awake;
            chunk.Ticks[column] = _tick;
        }
    }

    /// <summary>Adds the outlines of the colliders to <paramref name="lines"/>.</summary>
    public void DrawDebug(DebugLines lines, Vector4 still, Vector4 dynamic, Vector4 sleeping, Vector4 kinematic)
    {
        foreach (var chunk in _query)
        {
            var bodies = chunk.ReadColumn<Body3D>();
            var colliders = chunk.ReadColumn<Collider3D>();
            for (var row = 0; row < bodies.Length; row++)
            {
                if (colliders[row].Shape.Value is not { } shape)
                    continue;
                var slot = bodies[row].Slot - 1;
                var color = bodies[row].Mode switch
                {
                    BodyMode.Static => still,
                    BodyMode.Kinematic => kinematic,
                    _ => slot >= 0 && _backend.IsBodyOf(slot, chunk.Entities[row]) && !_backend.IsAwake(slot) ? sleeping : dynamic,
                };
                var global = chunk.Has<GlobalTransform>() ? chunk.ReadColumn<GlobalTransform>()[row] : GlobalTransform.From(chunk.ReadColumn<LocalTransform>()[row]);
                var place = global.ToTransform3D();
                place.Origin += EntityPlace.CellOffset(chunk, row, _space.World3D.OriginCell);
                shape.DrawDebug(lines, place * new Transform3D(Basis.FromQuaternion(colliders[row].Rotation), colliders[row].Offset), color);
            }
        }
    }
}
