using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a body in the 2D physics (docs/physics/physics.md#bodies-of-entities), together with a <see cref="Collider2D"/> and a
/// <see cref="LocalTransform2D"/>. One that moves should have a <see cref="BodyVelocity2D"/> too. It shares the space of the tree's root with the
/// bodies of nodes. <c>default</c> is a static body on no layer: start from a constructor.
/// </summary>
/// <param name="mode">What moves it.</param>
[Component]
public struct Body2D(BodyMode mode)
{
    /// <summary>In kg; 0 takes it from the shape's area, at 1 kg/m². Dynamic bodies only, as what follows up to <see cref="CanSleep"/>.</summary>
    public float Mass = 1f;

    /// <summary>How much of the space's gravity it feels.</summary>
    public float GravityScale = 1f;

    /// <summary>What of its velocity it loses, per second.</summary>
    public float LinearDamping = 0.1f;

    /// <summary>What of its spin it loses, per second.</summary>
    public float AngularDamping = 0.3f;

    /// <summary>Axes it may not move or turn along: <see cref="AxisLock.LinearX"/>, <see cref="AxisLock.LinearY"/> and <see cref="AxisLock.AngularZ"/>.</summary>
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

    /// <summary>What moves it. Attached to a <see cref="Parent"/>, it goes where that goes instead, a dynamic body as a kinematic one.</summary>
    public BodyMode Mode = mode;

    /// <summary>Checks its way against other moving bodies too, for small, fast things. Static ones always stop it.</summary>
    public bool Continuous;

    /// <summary>It may stop being simulated while it lies still.</summary>
    public bool CanSleep = true;

    /// <summary>
    /// What it touches after a step is told with <see cref="ContactBegan"/> and <see cref="ContactEnded"/> events. A static or kinematic body
    /// only touches dynamic ones.
    /// </summary>
    public bool ReportsContacts;

    /// <summary>A dynamic body.</summary>
    public Body2D()
        : this(BodyMode.Dynamic)
    {
    }

    /// <summary>A dynamic body of <paramref name="mass"/> kg.</summary>
    /// <param name="mass">In kg; 0 takes it from the shape's area.</param>
    public Body2D(float mass)
        : this(BodyMode.Dynamic) => Mass = mass;
}

/// <summary>
/// The shape of a <see cref="Body2D"/>. Entities may share a shape, and should. After a change to the resource, write the component of the
/// entities that use it.
/// </summary>
[Component]
public struct Collider2D
{
    /// <summary>The shape. Dynamic bodies need a convex one.</summary>
    public ResourceHandle<Shape2D> Shape;

    /// <summary>Where it is in the entity, in pixels.</summary>
    public Vector2 Offset;

    /// <summary>How it is turned in the entity, in radians.</summary>
    public float Rotation;

    /// <summary>A collider.</summary>
    /// <param name="shape">The shape. It stays in memory until <see cref="ResourceHandle.Release{T}"/>.</param>
    /// <param name="offset">Where it is in the entity, in pixels.</param>
    /// <param name="rotation">How it is turned in the entity, in radians.</param>
    public Collider2D(Shape2D shape, Vector2 offset = default, float rotation = 0f)
    {
        Shape = ResourceHandle.Of(shape);
        Offset = offset;
        Rotation = rotation;
    }
}

/// <summary>
/// How a <see cref="Body2D"/> moves. The simulation writes a dynamic body's after every fixed step; what a system writes goes into the next
/// step. A kinematic body moves by it when its transform is left alone. With it, the entity's <see cref="GlobalTransform2D"/> moves smoothly
/// between the steps.
/// </summary>
/// <param name="linear">In px/s.</param>
/// <param name="angular">In rad/s.</param>
[Component]
public struct BodyVelocity2D(Vector2 linear, float angular = 0f)
{
    /// <summary>In px/s.</summary>
    public Vector2 Linear = linear;

    /// <summary>In rad/s.</summary>
    public float Angular = angular;

    internal Vector2 Back;    // from where it is to where it was a step ago
    internal float BackTurn;  // the same for its rotation, the short way round
    internal bool Moved;      // whether the two count

    /// <summary>It lies still and is not simulated until something touches or moves it.</summary>
    public bool Sleeping { readonly get; internal set; }

    /// <summary>The transform to draw it at, <paramref name="fraction"/> of the way from the step before to the last one.</summary>
    internal readonly LocalTransform2D Between(in LocalTransform2D now, float fraction) => new(
        now.Translation + Back * (1f - fraction), now.Rotation + BackTurn * (1f - fraction), now.Scale, now.Skew);
}
