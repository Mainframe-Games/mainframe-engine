using System.Numerics;
using System.Runtime.InteropServices;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace MainframeEngine;

/// <summary>
/// The <see cref="Body2D"/>s of a world in a <see cref="PhysicsSpace2D"/>, as <see cref="EntityBodies3D"/> in 3D (ADRs 0348, 0349).
/// <see cref="Push"/> gives the simulation what the game changed, going only over chunks somebody wrote; <see cref="WriteBack"/> gives the
/// components what the step moved, going only over bodies that were awake.
/// </summary>
internal sealed unsafe partial class EntityBodies2D : IJobChunk
{
    private const int EventsPerSlice = 256;
    private const int EventsForJobs = 1024; // fewer are written before a sleeping worker would have started
    private const int KeptPlacements = 64;  // of one shape

    private static readonly ProfilerMarker PushMarker = new("Entity bodies push 2D", ProfilerCategory.Physics);
    private static readonly ProfilerMarker WriteMarker = new("Entity bodies write back 2D", ProfilerCategory.Physics);

    private readonly World _world;
    private readonly PhysicsSpace2D _space;
    private readonly float _pixelsPerMeter;
    private readonly Query _query;
    private readonly List<ShapeGeometry2D> _geometry = [];
    private readonly Stack<int> _free = [];
    private Given[] _given = new Given[256]; // by slot
    private B2ShapeId[] _shapeIds = new B2ShapeId[16];
    private List<int> _driven = []; // kinematic bodies that the last step took to a new transform
    private List<int> _wereDriven = [];
    private B2BodyEvents _moves;
    private int _slots;
    private int _count;
    private long _step;
    private ulong _lastRun;
    private ulong _tick;
    private float _delta;
    private bool _loggedShape;
    private readonly EntityJoints2D _joints;

    /// <summary>A body, and what the simulation and the components last agreed on about it.</summary>
    private struct Given
    {
        public Entity Entity; // null: the slot is free
        public B2BodyId Id;
        public Body2D Body;
        public Collider2D Collider;
        public ShapeGeometry2D[]? Shapes; // null when they cannot be used
        public Vector2 Scale;
        public Vector2 Position;
        public Vector2 Linear;
        public float Rotation;
        public float Angular;
        public long DrivenAt;
        public bool Attached;
        public bool Character;
        public bool Tiles; // of a chunk of a TileLayer: not counted, and its entity need not have a Body2D
        public List<EntityJoints2D.Held>? Joints; // that hold it now
        public bool StaysAwake; // a kinematic body that moves by its velocity
    }

    public EntityBodies2D(World world, PhysicsSpace2D space)
    {
        _world = world;
        _space = space;
        _pixelsPerMeter = space.PixelsPerMeter;
        _query = world.Query<Body2D, Collider2D, LocalTransform2D>();
        _tileLayers = world.Query<TileLayer, LocalTransform2D>();
        _triggers = world.Query<Trigger2D, Collider2D, LocalTransform2D>();
        _characters = world.QueryBuilder().With<Character2D>().With<BodyVelocity2D>().With<Body2D>().With<Collider2D>().With<LocalTransform2D>().Without<Parent>().Build();
        _characterJob = new CharacterJob(this);
        _joints = new EntityJoints2D(world, space, this);
        world.AdvanceChangeTick(); // the tick before the first step is one that something can be newer than
    }

    /// <summary>The bodies of entities in the space.</summary>
    public int Count => _count + _tileBodies;

    /// <summary>The <see cref="BodyJoint2D"/>s of the world.</summary>
    public EntityJoints2D Joints => _joints;

    /// <summary>The joints that hold the body in <paramref name="slot"/>.</summary>
    internal List<EntityJoints2D.Held> JointsOf(int slot) => _given[slot].Joints ??= [];

    /// <summary>Box2D's id of the body in <paramref name="slot"/>.</summary>
    internal B2BodyId IdOf(int slot) => _given[slot].Id;

    /// <summary>Whether a world has any, or a trigger: cheap enough to ask at every step.</summary>
    public static bool AnyIn(World world)
    {
        foreach (var chunk in world.Query<Body2D, Collider2D, LocalTransform2D>())
            return chunk.Count > 0;
        foreach (var chunk in world.Query<Trigger2D, Collider2D, LocalTransform2D>())
            return chunk.Count > 0;
        return AnyTilesIn(world);
    }

    /// <summary>The slot that an entity's body has as its user data. False for the ground that joints to the world hold on to.</summary>
    public static bool TryGetSlot(in B2UserData data, out int slot)
    {
        slot = (int)data.GetSigned(-1);
        return slot >= 0;
    }

    public Entity EntityOf(int slot) => _given[slot].Entity;

    /// <summary>Box2D's id of an entity's body; <c>default</c> when it has none.</summary>
    public B2BodyId BodyOf(Entity entity) => TryFind(entity, out var slot) ? _given[slot].Id : default;

    public bool Carries(int slot, uint layers) =>
        _given[slot] is { Character: false } given && given.Body.Mode != BodyMode.Static && (given.Body.Layer & layers) != 0;

    internal bool TryFind(Entity entity, out int slot)
    {
        slot = _world.TryGet<Body2D>(entity, out var body) ? body.Slot - 1 : -1;
        return IsBodyOf(slot, entity);
    }

    private bool IsBodyOf(int slot, Entity entity) => slot >= 0 && slot < _slots && _given[slot].Entity == entity;

    public bool ApplyImpulse(Entity entity, Vector2 impulse, Vector2? position)
    {
        if (!TryFind(entity, out var slot) || !IsSimulated(slot))
            return false;
        // What the game wrote since the step counts first: the impulse adds to it.
        var has = _world.Has<BodyVelocity2D>(entity);
        if (has)
        {
            ref readonly var velocity = ref _world.Read<BodyVelocity2D>(entity);
            SetVelocity(slot, velocity.Linear, velocity.Angular);
        }

        ref var given = ref _given[slot];
        if (position is { } at)
            b2Body_ApplyLinearImpulse(given.Id, ToBox(impulse), ToBox(at), true);
        else
            b2Body_ApplyLinearImpulseToCenter(given.Id, ToBox(impulse), true);
        ReadVelocity(ref given);
        if (!has)
            return true;
        ref var after = ref _world.Get<BodyVelocity2D>(entity);
        (after.Linear, after.Angular, after.Sleeping) = (given.Linear, given.Angular, false);
        return true;
    }

    public bool ApplyForce(Entity entity, Vector2 force, Vector2? position)
    {
        if (!TryFind(entity, out var slot) || !IsSimulated(slot))
            return false;
        if (position is { } at)
            b2Body_ApplyForce(_given[slot].Id, ToBox(force), ToBox(at), true);
        else
            b2Body_ApplyForceToCenter(_given[slot].Id, ToBox(force), true);
        return true;
    }

    private B2Vec2 ToBox(Vector2 pixels) => PhysicsSpace2D.ToB2(pixels / _pixelsPerMeter);

    private bool IsSimulated(int slot) => TypeOf(_given[slot].Body.Mode, _given[slot].Attached || _given[slot].Character) == B2BodyType.b2_dynamicBody;

    // One that is attached, or moves as a character, is not simulated whatever its mode.
    private static B2BodyType TypeOf(BodyMode mode, bool led) => mode switch
    {
        BodyMode.Static => B2BodyType.b2_staticBody,
        BodyMode.Dynamic when !led => B2BodyType.b2_dynamicBody,
        _ => B2BodyType.b2_kinematicBody,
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
        _delta = delta;

        var rows = 0;
        foreach (var chunk in _query)
        {
            rows += chunk.Count;
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform2D>();
            var changes = Changes.None;
            if (chunk.HasChanged<Body2D>(_lastRun))
                changes |= Changes.Settings;
            if (chunk.HasChanged<Collider2D>(_lastRun))
                changes |= Changes.Shape;
            if (attached ? chunk.HasChanged<GlobalTransform2D>(_lastRun) : chunk.HasChanged<LocalTransform2D>(_lastRun))
                changes |= Changes.Place;
            if (chunk.Has<BodyVelocity2D>() && chunk.HasChanged<BodyVelocity2D>(_lastRun))
                changes |= Changes.Velocity;
            if (changes != Changes.None)
                PushChunk(chunk, changes, attached);
        }

        if (rows != _count) // every row has a body of its own now, so the rest are of entities that are gone
            TakeBack();
        foreach (var slot in _wereDriven)
            Stop(slot);
        PushTiles();
        _joints.Join();
        MoveCharacters();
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

    private void PushChunk(in ChunkView chunk, Changes changes, bool attached)
    {
        var entities = chunk.Entities;
        var bodies = chunk.ReadColumn<Body2D>();
        var colliders = chunk.ReadColumn<Collider2D>();
        var moves = chunk.Has<BodyVelocity2D>();
        var character = moves && !attached && chunk.Has<Character2D>();
        for (var row = 0; row < bodies.Length; row++)
        {
            ref readonly var body = ref bodies[row];
            var slot = body.Slot - 1;
            var known = IsBodyOf(slot, entities[row]); // a copy of an entity comes with the original's slot
            if (known && (_given[slot].Attached != attached || _given[slot].Character != character || _given[slot].Body.Mode != body.Mode))
            {
                Remove(slot);
                known = false;
            }

            if (!known)
            {
                if (attached && chunk.ReadColumn<GlobalTransform2D>()[row].Value.Equals(default))
                    continue; // spawned since the last propagation: nobody knows yet where it is
                Create(chunk, row, attached, character);
                continue;
            }

            ref var given = ref _given[slot];
            var settings = (changes & Changes.Settings) != 0 && !Same(given.Body, body);
            var place = new Place(given.Position, given.Rotation, given.Scale);
            if ((changes & (Changes.Shape | Changes.Place)) != 0)
                place = PlaceOf(chunk, row, attached);
            var shape = (changes & Changes.Shape) != 0 && (!Same(given.Collider, colliders[row]) || ResourceChanged(given.Collider)) ||
                Vector2.DistanceSquared(given.Scale, place.Scale) > 1e-10f;
            if (settings)
            {
                _reportingChanged |= given.Body.ReportsContacts != body.ReportsContacts;
                given.Body = body;
            }

            if (shape)
            {
                given.Collider = colliders[row];
                given.Scale = place.Scale;
                SetShapes(ref given, ShapesOf(entities[row], colliders[row], place.Scale, IsSimulated(slot) || character));
            }

            if (settings || shape)
                SetProperties(slot);
            if (place.Position == given.Position && place.Rotation == given.Rotation)
            {
                if (moves && !attached && !character && (changes & Changes.Velocity) != 0 && body.Mode != BodyMode.Static && given.DrivenAt != _step - 1) // Stop does it for those that were driven
                    TakeVelocity(chunk, row, slot);
                continue;
            }

            switch (TypeOf(body.Mode, attached || character))
            {
                case B2BodyType.b2_kinematicBody when character: // moves by its velocity; a new place is a jump there
                    if (place.Position != given.Position)
                        Put(ref given, place.Position, given.Rotation);
                    break;
                case B2BodyType.b2_kinematicBody:
                    Drive(chunk, row, slot, place, attached);
                    break;
                case B2BodyType.b2_dynamicBody:
                    Put(ref given, place.Position, place.Rotation);
                    if (!moves)
                        break;
                    chunk.Column<BodyVelocity2D>()[row].Moved = false;
                    TakeVelocity(chunk, row, slot);
                    break;
                default:
                    _space.WakeTouching(given.Id); // Box2D does not wake what rests on a static body that moves
                    Put(ref given, place.Position, place.Rotation);
                    break;
            }
        }
    }

    private void TakeVelocity(in ChunkView chunk, int row, int slot)
    {
        ref readonly var velocity = ref chunk.ReadColumn<BodyVelocity2D>()[row];
        SetVelocity(slot, velocity.Linear, velocity.Angular);
    }

    /// <summary>Does nothing, and wakes nobody, when it is what the last step left.</summary>
    private void SetVelocity(int slot, Vector2 linear, float angular)
    {
        ref var given = ref _given[slot];
        if (linear == given.Linear && angular == given.Angular)
            return;
        (given.Linear, given.Angular) = (linear, angular);
        if (given.Body.Mode == BodyMode.Kinematic || given.Attached)
        {
            var moves = linear != Vector2.Zero || angular != 0f;
            if (moves != given.StaysAwake)
            {
                // A slow one would fall asleep on its way, and a sleeping one does not take along what sleeps on it.
                given.StaysAwake = moves;
                b2Body_EnableSleep(given.Id, !moves && given.Body.CanSleep);
                if (moves)
                    _space.WakeTouching(given.Id);
            }
        }

        b2Body_SetLinearVelocity(given.Id, ToBox(linear));
        b2Body_SetAngularVelocity(given.Id, angular);
    }

    private void ReadVelocity(ref Given given)
    {
        given.Linear = PhysicsSpace2D.ToNumerics(b2Body_GetLinearVelocity(given.Id)) * _pixelsPerMeter;
        given.Angular = b2Body_GetAngularVelocity(given.Id);
    }

    private void Put(ref Given given, Vector2 position, float rotation)
    {
        (given.Position, given.Rotation) = (position, rotation);
        b2Body_SetTransform(given.Id, ToBox(position), b2MakeRot(rotation));
        if (given.Body.Mode != BodyMode.Static)
            b2Body_SetAwake(given.Id, true);
    }

    /// <summary>Has a kinematic body arrive at its transform with the end of the step, so that what it meets is pushed and not passed through.</summary>
    private void Drive(in ChunkView chunk, int row, int slot, in Place to, bool attached)
    {
        ref var given = ref _given[slot];
        if (given.DrivenAt != _step - 1)
            _space.WakeTouching(given.Id);
        var (from, turned) = (given.Position, given.Rotation);
        Aim(slot, to.Position, to.Rotation);
        _driven.Add(slot);
        if (attached || !chunk.TryGetColumn<BodyVelocity2D>(out var velocities))
            return;
        ref var velocity = ref velocities[row];
        velocity.Back = from - to.Position;
        velocity.BackTurn = PhysicsSpace2D.AngleBetween(to.Rotation, turned);
        velocity.Moved = true;
    }

    private void Aim(int slot, Vector2 position, float rotation)
    {
        ref var given = ref _given[slot];
        b2Body_SetAwake(given.Id, true);
        b2Body_SetTargetTransform(given.Id, new B2Transform(ToBox(position), b2MakeRot(rotation)), _delta, true);
        (given.Position, given.Rotation) = (position, rotation);
        given.Linear = new Vector2(float.NaN); // not what a component says: the next velocity is a new one whatever it is
        given.DrivenAt = _step;
    }

    /// <summary>A kinematic body that arrived and has nowhere else to go: what is in its velocity counts again.</summary>
    private void Stop(int slot)
    {
        var entity = _given[slot].Entity;
        if (entity.IsNull || _given[slot].DrivenAt == _step || IsSimulated(slot) || _given[slot].Character)
            return;
        if (_given[slot].Attached || !_world.Has<BodyVelocity2D>(entity))
        {
            SetVelocity(slot, Vector2.Zero, 0f);
            return;
        }

        ref var velocity = ref _world.Get<BodyVelocity2D>(entity);
        velocity.Moved = false;
        SetVelocity(slot, velocity.Linear, velocity.Angular);
    }

    private int TakeSlot()
    {
        if (!_free.TryPop(out var slot))
            slot = _slots++;
        if (slot >= _given.Length)
            Array.Resize(ref _given, _given.Length * 2);
        return slot;
    }

    private void Create(in ChunkView chunk, int row, bool attached, bool character)
    {
        var entity = chunk.Entities[row];
        var slot = TakeSlot();
        ref var body = ref chunk.Column<Body2D>()[row];
        body.Slot = slot + 1;
        var place = PlaceOf(chunk, row, attached);
        ref var given = ref _given[slot];
        given = new Given
        {
            Entity = entity,
            Body = body,
            Collider = chunk.ReadColumn<Collider2D>()[row],
            Scale = place.Scale,
            Position = place.Position,
            Rotation = place.Rotation,
            Attached = attached,
            Character = character,
            DrivenAt = -1,
        };
        _count++;
        _reportingChanged |= body.ReportsContacts;

        var def = b2DefaultBodyDef();
        def.type = TypeOf(body.Mode, attached || character);
        def.position = ToBox(place.Position);
        def.rotation = b2MakeRot(place.Rotation);
        def.userData = B2UserData.Signed(slot);
        given.Id = b2CreateBody(_space.Box2D, def);
        SetShapes(ref given, ShapesOf(entity, given.Collider, place.Scale, IsSimulated(slot) || character));
        SetProperties(slot);
        if (def.type == B2BodyType.b2_staticBody || attached || character || !chunk.TryGetColumn<BodyVelocity2D>(out var velocities))
            return;
        velocities[row].Moved = false;
        TakeVelocity(chunk, row, slot);
    }

    private void SetProperties(int slot)
    {
        ref var given = ref _given[slot];
        ref readonly var body = ref given.Body;
        var id = given.Id;
        var count = ReadShapeIds(id);
        var filter = PhysicsSpace2D.PackFilter(body.Layer, body.Mask);
        for (var i = 0; i < count; i++)
        {
            if (b2Shape_GetFilter(_shapeIds[i]).categoryBits != filter.categoryBits)
                b2Shape_SetFilter(_shapeIds[i], filter);
            b2Shape_SetFriction(_shapeIds[i], body.Friction);
            b2Shape_SetRestitution(_shapeIds[i], body.Bounce);
        }

        if (!IsSimulated(slot))
        {
            b2Body_SetGravityScale(id, 0f);
            if (body.Mode != BodyMode.Static)
                b2Body_EnableSleep(id, body.CanSleep && !given.StaysAwake && !given.Character); // characters move at every step
            return;
        }

        if (body.Mass > 0f)
            PhysicsSpace2D.SetMass(id, body.Mass);
        else
            b2Body_ApplyMassFromShapes(id);
        b2Body_SetGravityScale(id, body.GravityScale);
        b2Body_SetLinearDamping(id, body.LinearDamping);
        b2Body_SetAngularDamping(id, body.AngularDamping);
        b2Body_SetBullet(id, body.Continuous);
        b2Body_SetMotionLocks(id, new B2MotionLocks((body.LockedAxes & AxisLock.LinearX) != 0, (body.LockedAxes & AxisLock.LinearY) != 0, (body.LockedAxes & AxisLock.AngularZ) != 0));
        b2Body_EnableSleep(id, body.CanSleep);
        b2Body_SetAwake(id, true);
    }

    private void Remove(int slot)
    {
        _reportingChanged |= _given[slot].Body.ReportsContacts;
        Destroy(slot);
        _count--;
    }

    private void Destroy(int slot)
    {
        if (_given[slot].Joints is { Count: > 0 })
            _joints.OnBodyRemoved(slot);
        _space.WakeTouching(_given[slot].Id);
        b2DestroyBody(_given[slot].Id);
        _given[slot] = default;
        _free.Push(slot);
    }

    private void TakeBack()
    {
        for (var slot = 0; slot < _slots; slot++)
        {
            var entity = _given[slot].Entity;
            if (entity.IsNull || _given[slot].Tiles)
                continue;
            if (!_world.IsAlive(entity) || !_world.Has<Collider2D>(entity) || !_world.Has<LocalTransform2D>(entity) ||
                !_world.TryGet<Body2D>(entity, out var body) || body.Slot != slot + 1)
                Remove(slot);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shapes and places
    // ------------------------------------------------------------------------------------------------------------

    private int ReadShapeIds(B2BodyId id)
    {
        var count = b2Body_GetShapeCount(id);
        if (count > _shapeIds.Length)
            _shapeIds = new B2ShapeId[Math.Max(count, _shapeIds.Length * 2)];
        return b2Body_GetShapes(id, _shapeIds, _shapeIds.Length);
    }

    private void SetShapes(ref Given given, ShapeGeometry2D[]? shapes)
    {
        var count = ReadShapeIds(given.Id);
        if (count > 0)
            _space.WakeTouching(given.Id);
        for (var i = 0; i < count; i++)
            b2DestroyShape(_shapeIds[i], false);
        given.Shapes = shapes;
        if (shapes is null)
            return;
        var def = b2DefaultShapeDef();
        def.filter = PhysicsSpace2D.PackFilter(given.Body.Layer, given.Body.Mask);
        def.enableCustomFiltering = true;
        def.enableSensorEvents = false; // areas do not report entities
        def.enableContactEvents = false;
        def.updateBodyMass = false;
        foreach (ref readonly var geometry in shapes.AsSpan())
            PhysicsSpace2D.CreateShape(given.Id, def, geometry);
    }

    /// <summary>Null for an entity whose shape cannot be used: its body touches nothing.</summary>
    private ShapeGeometry2D[]? ShapesOf(Entity entity, in Collider2D collider, Vector2 scale, bool convex)
    {
        string problem;
        if (collider.Shape.Value is not { } shape)
        {
            problem = "its Collider2D has no shape";
        }
        else if (convex && shape.IsConcave)
        {
            problem = $"{shape.GetType().Name} only works on static or kinematic bodies";
        }
        else
        {
            var made = shape.Geometry ??= [];
            var key = (collider.Offset, collider.Rotation, scale, _pixelsPerMeter);
            if (!made.TryGetValue(key, out var shapes))
            {
                _geometry.Clear();
                shape.CreateGeometry(_geometry, Transform2D.FromTrs(Vector2.Zero, 0f, scale) * Transform2D.FromTrs(collider.Offset, collider.Rotation, Vector2.One), _pixelsPerMeter);
                shapes = [.. _geometry];
                if (made.Count == KeptPlacements)
                    made.Clear(); // bodies hold what they use
                made.Add(key, shapes);
            }

            if (shapes.Length > 0)
                return shapes;
            problem = $"{shape.GetType().Name} is empty, or too small for Box2D";
        }

        if (!_loggedShape)
            Log.Error($"[Physics2D] {entity} touches nothing: {problem}. Others like it are not reported.");
        _loggedShape = true;
        return null;
    }

    private static bool ResourceChanged(in Collider2D collider) => collider.Shape.Value is { Geometry: null };

    private readonly record struct Place(Vector2 Position, float Rotation, Vector2 Scale);

    private static Place PlaceOf(in ChunkView chunk, int row, bool attached)
    {
        if (attached)
        {
            ref readonly var global = ref chunk.ReadColumn<GlobalTransform2D>()[row].Value;
            return new Place(global.Origin, global.Rotation, global.Scale);
        }

        ref readonly var local = ref chunk.ReadColumn<LocalTransform2D>()[row];
        return new Place(local.Translation, local.Rotation, local.Scale);
    }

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
        _moves = b2World_GetBodyEvents(_space.Box2D); // one for every body that was awake
        if (_moves.moveCount >= EventsForJobs)
            Jobs.Shared.Schedule((_moves.moveCount + EventsPerSlice - 1) / EventsPerSlice, this, default, WriteMarker).Complete();
        else
            Write(_moves.moveEvents.AsSpan(0, _moves.moveCount));
        _moves = default;

        _joints.Measure();

        // What the game writes from here on is newer than all of this, and the propagation knows which chunks have moving bodies.
        _world.Bodies2DMovedSince = _tick - 1;
        _lastRun = _tick;
        _world.AdvanceChangeTick();
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var start = chunk * EventsPerSlice;
        Write(_moves.moveEvents.AsSpan(start, Math.Min(EventsPerSlice, _moves.moveCount - start)));
    }

    private void Write(ReadOnlySpan<B2BodyMoveEvent> moves)
    {
        foreach (ref readonly var move in moves)
        {
            if (!TryGetSlot(move.userData, out var slot))
                continue;
            ref var given = ref _given[slot];
            if (given.Attached || given.Character || given.DrivenAt == _step)
                continue; // a driven one is where the game put it
            var chunk = _world.Locate(given.Entity, out var row);
            var archetype = chunk.Archetype;
            var column = archetype.ColumnOf(ComponentType<LocalTransform2D>.Id);
            ref var local = ref ((LocalTransform2D*)(chunk.Data + chunk.Offsets[column]))[row];
            var before = local;
            local.Translation = given.Position = PhysicsSpace2D.ToNumerics(move.transform.p) * _pixelsPerMeter;
            local.Rotation = given.Rotation = b2Rot_GetAngle(move.transform.q);
            chunk.Ticks[column] = _tick; // several threads may write this same number

            if (IsSimulated(slot))
                ReadVelocity(ref given);
            column = archetype.ColumnOf(ComponentType<BodyVelocity2D>.Id);
            if (column < 0)
                continue;
            ref var velocity = ref ((BodyVelocity2D*)(chunk.Data + chunk.Offsets[column]))[row];
            if (IsSimulated(slot))
                (velocity.Linear, velocity.Angular) = (given.Linear, given.Angular);
            velocity.Back = before.Translation - local.Translation;
            velocity.BackTurn = PhysicsSpace2D.AngleBetween(local.Rotation, before.Rotation);
            velocity.Moved = !move.fellAsleep; // asleep, it stays where it is: no step comes that would end the movement
            velocity.Sleeping = move.fellAsleep;
            chunk.Ticks[column] = _tick;
        }
    }

    /// <summary>Adds the outlines of the colliders to <paramref name="lines"/>.</summary>
    public void DrawDebug(DebugLines lines, Vector4 still, Vector4 dynamic, Vector4 sleeping, Vector4 kinematic)
    {
        DrawTiles(lines, still);
        foreach (var chunk in _query)
        {
            var bodies = chunk.ReadColumn<Body2D>();
            var colliders = chunk.ReadColumn<Collider2D>();
            for (var row = 0; row < bodies.Length; row++)
            {
                if (colliders[row].Shape.Value is not { } shape)
                    continue;
                var slot = bodies[row].Slot - 1;
                var color = bodies[row].Mode switch
                {
                    BodyMode.Static => still,
                    BodyMode.Kinematic => kinematic,
                    _ => IsBodyOf(slot, chunk.Entities[row]) && !b2Body_IsAwake(_given[slot].Id) ? sleeping : dynamic,
                };
                var global = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>()[row] : GlobalTransform2D.From(chunk.ReadColumn<LocalTransform2D>()[row]);
                shape.DrawDebug(lines, global.Value * Transform2D.FromTrs(colliders[row].Offset, colliders[row].Rotation, Vector2.One), color);
            }
        }
    }
}
