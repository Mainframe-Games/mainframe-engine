using System.Numerics;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace MainframeEngine;

/// <summary>
/// One Box2D world with the bodies and joints of the entities: the physics side of a <see cref="World2D"/>, owned by the
/// <see cref="PhysicsServer2D"/>. The 2D counterpart of <see cref="PhysicsSpace3D"/>.
/// </summary>
/// <remarks>
/// Box2D.NET 3.1.654 allocates a little managed memory inside every <c>b2World_Step</c> (a step context and solver
/// arrays); the engine's own per-step code does not allocate (ADR 0023).
/// </remarks>
public sealed partial class PhysicsSpace2D : IDisposable
{
    private static readonly b2CustomFilterFcn CustomFilter = ShouldCollide;

    private readonly B2WorldId _world;
    private readonly PhysicsSettings2D _settings;
    private B2ContactData[] _contactScratch = new B2ContactData[16];
    private B2BodyId _worldBody;
    private bool _hasWorldBody;
    private long _step;
    private bool _disposed;

    internal PhysicsSpace2D(World2D world, World entities, PhysicsSettings2D settings)
    {
        World2D = world;
        _settings = settings;
        PixelsPerMeter = settings.PixelsPerMeter;
        var def = b2DefaultWorldDef();
        def.gravity = ToB2(settings.Gravity / PixelsPerMeter);
        def.enableSleep = settings.AllowSleep;
        def.enableContinuous = settings.EnableContinuous;
        _world = b2CreateWorld(def);
        b2World_SetCustomFilterCallback(_world, CustomFilter, this);
        Entities = new EntityBodies2D(entities, this);
        world.PhysicsSpace = this;
    }

    /// <summary>The world it is of.</summary>
    public World2D World2D { get; }

    /// <summary>The conversion factor used by this space (fixed when it was created).</summary>
    public float PixelsPerMeter { get; }

    /// <summary>Bodies in the space.</summary>
    public int ObjectCount => Entities.Count;

    /// <summary>Bodies currently awake (simulated).</summary>
    public int ActiveBodyCount => b2World_GetAwakeBodyCount(_world);

    /// <summary>Joints in the space (made or waiting for their bodies).</summary>
    public int JointCount => Entities.Joints.Count.All;

    /// <summary>Joints that hold something now.</summary>
    public int ActiveJointCount => Entities.Joints.Count.Holding;

    /// <summary>Joints that broke so far (the dev overlay shows the rate).</summary>
    public long BrokenJointTotal { get; private set; }

    public long StepCount => _step;

    internal B2WorldId Box2D => _world;

    /// <summary>The <see cref="Body2D"/>s.</summary>
    internal EntityBodies2D Entities { get; }

    /// <summary>
    /// Pushes an entity's dynamic body once, now, by <paramref name="impulse"/> (kg·px/s) at a point of the world, or at its centre of mass; its
    /// <see cref="BodyVelocity2D"/> changes with it. False when it has none in this space yet: a body is made in the first fixed step.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="impulse">In kg·px/s.</param>
    /// <param name="position">Where, in the world (px); null for its centre of mass.</param>
    public bool ApplyImpulse(Entity entity, Vector2 impulse, Vector2? position = null) => Entities.ApplyImpulse(entity, impulse, position);

    /// <summary>As <see cref="ApplyImpulse"/>, with a force (kg·px/s²) that acts during the next step.</summary>
    /// <param name="entity">The entity.</param>
    /// <param name="force">In kg·px/s².</param>
    /// <param name="position">Where, in the world (px); null for its centre of mass.</param>
    public bool ApplyForce(Entity entity, Vector2 force, Vector2? position = null) => Entities.ApplyForce(entity, force, position);

    /// <summary>Gravity in px/s².</summary>
    public Vector2 Gravity
    {
        get
        {
            var g = b2World_GetGravity(_world);
            return new Vector2(g.X, g.Y) * PixelsPerMeter;
        }
        set => b2World_SetGravity(_world, ToB2(value / PixelsPerMeter));
    }

    public PhysicsDirectSpaceState2D DirectSpaceState => World2D.DirectSpaceState;

    /// <summary>
    /// Test hook: when set, bytes allocated inside <c>b2World_Step</c> (Box2D.NET's own allocations) are added to
    /// <see cref="LibraryAllocatedBytes"/>, so the engine's overhead can be measured separately.
    /// </summary>
    internal static bool MeasureLibraryAllocations { get; set; }

    internal long LibraryAllocatedBytes { get; private set; }

    internal static B2Vec2 ToB2(Vector2 v) => new(v.X, v.Y);

    internal static Vector2 ToNumerics(B2Vec2 v) => new(v.X, v.Y);

    /// <summary>
    /// Box2D only collides when <c>(A.category &amp; B.mask) != 0 &amp;&amp; (B.category &amp; A.mask) != 0</c>. To get Godot's
    /// OR semantics, every shape passes that test (mask = all) and carries layer (low 32 bits) and mask (high 32 bits)
    /// in its category for <see cref="ShouldCollide"/>. Queries mask the low bits (the layer) as usual.
    /// </summary>
    internal static B2Filter PackFilter(uint layer, uint mask) => new(layer | ((ulong)mask << 32), ulong.MaxValue, 0);

    private static bool ShouldCollide(B2ShapeId a, B2ShapeId b, object context)
    {
        var filterA = b2Shape_GetFilter(a);
        var filterB = b2Shape_GetFilter(b);
        uint layerA = (uint)filterA.categoryBits, maskA = (uint)(filterA.categoryBits >> 32);
        uint layerB = (uint)filterB.categoryBits, maskB = (uint)(filterB.categoryBits >> 32);
        return (layerA & maskB) != 0 || (layerB & maskA) != 0;
    }

    /// <summary>A joint broke.</summary>
    internal void CountBrokenJoint() => BrokenJointTotal++;

    internal B2BodyId WorldBody()
    {
        if (_hasWorldBody)
            return _worldBody;
        var def = b2DefaultBodyDef(); // static, at the origin, no shapes: the anchor for joints of one body
        _worldBody = b2CreateBody(_world, def);
        _hasWorldBody = true;
        return _worldBody;
    }

    internal void WakeTouching(B2BodyId body)
    {
        var capacity = b2Body_GetContactCapacity(body);
        if (capacity > _contactScratch.Length)
            _contactScratch = new B2ContactData[Math.Max(capacity, _contactScratch.Length * 2)];
        var count = b2Body_GetContactData(body, _contactScratch, _contactScratch.Length);
        for (var i = 0; i < count; i++)
        {
            ref var contact = ref _contactScratch[i];
            var other = b2Shape_GetBody(contact.shapeIdA);
            if (other.Equals(body))
                other = b2Shape_GetBody(contact.shapeIdB);
            if (b2Body_GetType(other) != B2BodyType.b2_staticBody)
                b2Body_SetAwake(other, true);
        }
    }

    // New shapes do not wake sleeping bodies resting where they appear: wake every dynamic body in the chunk's bounds.
    internal void WakeInBounds(B2BodyId tiles)
    {
        if (b2Body_GetShapeCount(tiles) == 0)
            return;
        var aabb = b2Body_ComputeAABB(tiles);
        foreach (var id in SpaceQuery2D.Own.Overlap(_world, aabb, uint.MaxValue, tiles))
        {
            var body = b2Shape_GetBody(id);
            if (b2Body_GetType(body) == B2BodyType.b2_dynamicBody)
                b2Body_SetAwake(body, true);
        }
    }

    internal static B2ShapeId CreateShape(B2BodyId body, in B2ShapeDef def, in ShapeGeometry2D g) => g.Type switch
    {
        B2ShapeType.b2_circleShape => b2CreateCircleShape(body, def, g.Circle),
        B2ShapeType.b2_capsuleShape => b2CreateCapsuleShape(body, def, g.Capsule),
        B2ShapeType.b2_segmentShape => b2CreateSegmentShape(body, def, g.Segment),
        _ => b2CreatePolygonShape(body, def, g.Polygon),
    };

    /// <summary>Gives a body its mass, spread over its shapes.</summary>
    internal static void SetMass(B2BodyId body, float kilograms)
    {
        b2Body_ApplyMassFromShapes(body);
        var mass = b2Body_GetMassData(body);
        if (mass.mass > 0)
        {
            mass.rotationalInertia *= kilograms / mass.mass;
            mass.mass = kilograms;
        }
        else
        {
            mass = new B2MassData(kilograms, default, kilograms * 0.1f);
        }

        b2Body_SetMassData(body, mass);
    }

    internal void Step(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Entities.Push(delta);
        if (MeasureLibraryAllocations)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            b2World_Step(_world, delta, _settings.SubstepCount);
            LibraryAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        else
        {
            b2World_Step(_world, delta, _settings.SubstepCount);
        }

        Entities.WriteBack();
        _step++;
        Entities.SendContacts();
    }

    /// <summary>The signed turn from <paramref name="from"/> to <paramref name="to"/>, in (−π, π].</summary>
    internal static float AngleBetween(float from, float to)
    {
        var d = (to - from) % MathF.Tau;
        if (d > MathF.PI)
            d -= MathF.Tau;
        else if (d <= -MathF.PI)
            d += MathF.Tau;
        return d;
    }

    private static Vector2 Rotate(Vector2 v, float sin, float cos) => new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);

    private static readonly Vector4 StaticColor = new(0.35f, 0.85f, 0.35f, 1f);
    private static readonly Vector4 DynamicColor = new(1f, 0.6f, 0.2f, 1f);
    private static readonly Vector4 SleepingColor = new(0.55f, 0.55f, 0.6f, 1f);
    private static readonly Vector4 KinematicColor = new(0.35f, 0.65f, 1f, 1f);

    internal void DrawDebug(DebugLines lines, bool shapes = true)
    {
        if (shapes)
            Entities.DrawDebug(lines, StaticColor, DynamicColor, SleepingColor, KinematicColor);
        Entities.Joints.DrawDebug(lines);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(World2D.PhysicsSpace, this))
            World2D.PhysicsSpace = null;
        b2DestroyWorld(_world);
    }
}
