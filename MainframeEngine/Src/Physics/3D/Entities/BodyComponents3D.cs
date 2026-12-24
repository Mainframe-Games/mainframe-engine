using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>What moves a body.</summary>
public enum BodyMode : byte
{
    /// <summary>Nothing: it stands where it was put, and other bodies rest on it.</summary>
    Static,

    /// <summary>The game, by its transform or its velocity. It pushes dynamic bodies and nothing pushes it.</summary>
    Kinematic,

    /// <summary>The simulation: gravity, contacts and its velocity.</summary>
    Dynamic,
}

/// <summary>
/// Makes an entity a body in the 3D physics (docs/physics/physics.md#bodies-of-entities), together with a <see cref="Collider3D"/> and a
/// <see cref="LocalTransform"/>. One that moves should have a <see cref="BodyVelocity3D"/> too. It shares the space of the tree's root with the
/// bodies of nodes. <c>default</c> is a static body on no layer: start from a constructor.
/// </summary>
/// <param name="mode">What moves it.</param>
[Component]
public struct Body3D(BodyMode mode)
{
    /// <summary>In kg; 0 takes it from the shape's volume, at 1,000 kg/m³. Dynamic bodies only, as what follows up to <see cref="CanSleep"/>.</summary>
    public float Mass = 1f;

    /// <summary>How much of the space's gravity it feels.</summary>
    public float GravityScale = 1f;

    /// <summary>What of its velocity it loses, per second.</summary>
    public float LinearDamping = 0.1f;

    /// <summary>What of its spin it loses, per second.</summary>
    public float AngularDamping = 0.3f;

    /// <summary>Axes it may not move or turn along.</summary>
    public AxisLock LockedAxes;

    /// <summary>What it is: two bodies collide when the <see cref="Mask"/> of either has a layer of the other.</summary>
    public uint Layer = CollisionLayers.Default;

    /// <summary>What it collides with.</summary>
    public uint Mask = CollisionLayers.Default;

    /// <summary>How well it grips.</summary>
    public float Friction = PhysicsMaterial.DefaultFriction;

    /// <summary>How much of its speed it keeps when it bounces, from 0 to 1.</summary>
    public float Bounce;

    internal int Slot; // its body in the space, from 1
    internal uint Group; // bodies of one never touch each other; 0 is none

    /// <summary>What moves it. Attached to a <see cref="Parent"/>, it goes where that goes instead, a dynamic body as a kinematic one.</summary>
    public BodyMode Mode = mode;

    /// <summary>Checks the whole way it moves in a step, for small, fast things.</summary>
    public bool Continuous;

    /// <summary>It may stop being simulated while it lies still.</summary>
    public bool CanSleep = true;

    /// <summary>
    /// What it touches after a step is told with <see cref="ContactBegan"/> and <see cref="ContactEnded"/> events. A static or kinematic body
    /// only touches dynamic ones.
    /// </summary>
    public bool ReportsContacts;

    /// <summary>A dynamic body.</summary>
    public Body3D()
        : this(BodyMode.Dynamic)
    {
    }

    /// <summary>A dynamic body of <paramref name="mass"/> kg.</summary>
    /// <param name="mass">In kg; 0 takes it from the shape's volume.</param>
    public Body3D(float mass)
        : this(BodyMode.Dynamic) => Mass = mass;
}

/// <summary>
/// The shape of a <see cref="Body3D"/>. Entities may share a shape, and should: the physics library then keeps it once. After a change to
/// the resource, write the component of the entities that use it.
/// </summary>
[Component]
public struct Collider3D
{
    /// <summary>The shape. Dynamic bodies need a convex one.</summary>
    public ResourceHandle<Shape3D> Shape;

    /// <summary>Where it is in the entity.</summary>
    public Vector3 Offset;

    /// <summary>How it is turned in the entity.</summary>
    public Quaternion Rotation = Quaternion.Identity;

    /// <summary>No shape yet.</summary>
    public Collider3D()
    {
    }

    /// <summary>At <paramref name="offset"/>, turned by <paramref name="rotation"/>.</summary>
    /// <param name="shape">The shape. It stays in memory until <see cref="ResourceHandle.Release{T}"/>.</param>
    /// <param name="offset">Where it is in the entity.</param>
    /// <param name="rotation">How it is turned in the entity.</param>
    public Collider3D(Shape3D shape, Vector3 offset, Quaternion rotation)
    {
        Shape = ResourceHandle.Of(shape);
        Offset = offset;
        Rotation = rotation;
    }

    /// <summary>In the middle of the entity.</summary>
    /// <param name="shape">The shape.</param>
    public Collider3D(Shape3D shape)
        : this(shape, Vector3.Zero, Quaternion.Identity)
    {
    }

    /// <summary>At <paramref name="offset"/>, not turned.</summary>
    /// <param name="shape">The shape.</param>
    /// <param name="offset">Where it is in the entity.</param>
    public Collider3D(Shape3D shape, Vector3 offset)
        : this(shape, offset, Quaternion.Identity)
    {
    }
}

/// <summary>
/// How a <see cref="Body3D"/> moves. The simulation writes a dynamic body's after every fixed step; what a system writes goes into the next
/// step. A kinematic body moves by it when its transform is left alone. With it, the entity's <see cref="GlobalTransform"/> moves smoothly
/// between the steps.
/// </summary>
/// <param name="linear">In m/s.</param>
/// <param name="angular">In rad/s about each axis of the world.</param>
[Component]
public struct BodyVelocity3D(Vector3 linear, Vector3 angular = default)
{
    /// <summary>In m/s.</summary>
    public Vector3 Linear = linear;

    /// <summary>In rad/s about each axis of the world.</summary>
    public Vector3 Angular = angular;

    internal Vector3 Back;         // from where it is to where it was a step ago
    internal Quaternion BackTurn;  // how it was turned then
    internal bool Moved;           // whether the two count

    /// <summary>It lies still and is not simulated until something touches or moves it.</summary>
    public bool Sleeping { readonly get; internal set; }

    /// <summary>The transform to draw it at, <paramref name="fraction"/> of the way from the step before to the last one.</summary>
    internal readonly LocalTransform Between(in LocalTransform now, float fraction) => new(
        now.Translation + Back * (1f - fraction), Quaternion.Lerp(BackTurn, now.Rotation, fraction), now.Scale);
}
