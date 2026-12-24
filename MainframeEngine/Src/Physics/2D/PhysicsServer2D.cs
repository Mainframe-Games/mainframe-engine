using System.Numerics;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2MathFunction;

namespace MainframeEngine;

/// <summary>A ray hit from <see cref="PhysicsDirectSpaceState2D.RayCast"/> (pixels).</summary>
/// <param name="Entity">The entity whose <see cref="Body2D"/> was hit.</param>
/// <param name="Position">Where it was hit.</param>
/// <param name="Normal">Of the surface there.</param>
/// <param name="Fraction">Where along <c>from → to</c> the hit is (0..1).</param>
public readonly record struct RayHit2D(Entity Entity, Vector2 Position, Vector2 Normal, float Fraction);

/// <summary>The first contact of a swept shape from <see cref="PhysicsDirectSpaceState2D.ShapeCast"/> (pixels).</summary>
/// <param name="Entity">The entity whose <see cref="Body2D"/> was hit.</param>
/// <param name="Position">Where it was hit.</param>
/// <param name="Normal">Of the surface there (zero when the shape starts overlapping).</param>
/// <param name="Fraction">How much of the motion (0..1) comes before the contact.</param>
public readonly record struct ShapeCastHit2D(Entity Entity, Vector2 Position, Vector2 Normal, float Fraction);

/// <summary>
/// Immediate queries against a <see cref="World2D"/>'s physics (Godot's <c>PhysicsDirectSpaceState2D</c>), in pixels:
/// raycasts, shape casts and overlap tests. Same rules as <see cref="PhysicsDirectSpaceState3D"/>.
/// </summary>
public sealed class PhysicsDirectSpaceState2D
{
    private readonly World2D _world;

    internal PhysicsDirectSpaceState2D(World2D world)
    {
        _world = world;
    }

    /// <summary>Casts a ray from <paramref name="from"/> to <paramref name="to"/>; returns the closest body hit.</summary>
    /// <param name="from">Where it starts.</param>
    /// <param name="to">Where it ends.</param>
    /// <param name="hit">What it hit.</param>
    /// <param name="collisionMask">The layers it can hit.</param>
    /// <param name="exclude">An entity whose body it goes through.</param>
    public bool RayCast(Vector2 from, Vector2 to, out RayHit2D hit, uint collisionMask = CollisionLayers.All, Entity exclude = default)
    {
        hit = default;
        return _world.PhysicsSpace is { } space && space.RayCast(from, to, out hit, collisionMask, space.Entities.BodyOf(exclude));
    }

    /// <summary>Sweeps <paramref name="shape"/> (convex) placed by <paramref name="from"/> along <paramref name="motion"/>.</summary>
    /// <param name="shape">The shape.</param>
    /// <param name="from">Where it starts.</param>
    /// <param name="motion">How far it goes.</param>
    /// <param name="hit">What it touched first.</param>
    /// <param name="collisionMask">The layers it can touch.</param>
    /// <param name="exclude">An entity whose body it goes through.</param>
    public bool ShapeCast(Shape2D shape, in Transform2D from, Vector2 motion, out ShapeCastHit2D hit, uint collisionMask = CollisionLayers.All, Entity exclude = default)
    {
        ArgumentNullException.ThrowIfNull(shape);
        hit = default;
        return _world.PhysicsSpace is { } space
            && space.ShapeCast(MakeProxy(space, shape, from), motion, out hit, collisionMask, space.Entities.BodyOf(exclude));
    }

    /// <summary>Adds the entities whose bodies overlap <paramref name="shape"/> at <paramref name="transform"/> to <paramref name="results"/>.</summary>
    public int IntersectShape(Shape2D shape, in Transform2D transform, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        return _world.PhysicsSpace is { } space ? space.IntersectShape(MakeProxy(space, shape, transform), results, collisionMask) : 0;
    }

    /// <summary>Adds the entities whose bodies contain <paramref name="point"/> to <paramref name="results"/>.</summary>
    public int IntersectPoint(Vector2 point, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(results);
        return _world.PhysicsSpace is { } space ? space.IntersectPoint(point, results, collisionMask) : 0;
    }

    [ThreadStatic]
    private static List<ShapeGeometry2D>? t_geometry;

    private static B2ShapeProxy MakeProxy(PhysicsSpace2D space, Shape2D shape, in Transform2D transform)
    {
        if (shape is CompoundShape2D || (shape.IsConcave && shape is not SegmentShape2D))
            throw new NotSupportedException($"{shape.GetType().Name} cannot be used as a query shape.");
        var geometry = t_geometry ??= new List<ShapeGeometry2D>(4);
        geometry.Clear();
        shape.CreateGeometry(geometry, transform, space.PixelsPerMeter);
        if (geometry.Count == 0)
            throw new ArgumentException($"{shape.GetType().Name} produced no geometry.", nameof(shape));
        var proxy = geometry[0].MakeProxy(b2Vec2_zero, b2Rot_identity);
        geometry.Clear();
        return proxy;
    }
}

/// <summary>
/// The 2D physics server (Box2D.NET 3.1, a C# port of Box2D v3). The entities with a <see cref="Body2D"/> are in its <see cref="Space"/>, which
/// it makes in the first fixed step that has one. They work in pixels; the server converts with <see cref="PhysicsSettings2D.PixelsPerMeter"/>.
/// Same lifecycle as <see cref="PhysicsServer3D"/>. Box2D steps single-threaded.
/// </summary>
public sealed class PhysicsServer2D : IFixedStepServer, IFrameServer
{
    private bool _disposed;

    public PhysicsServer2D(PhysicsSettings2D? settings = null)
    {
        Settings = settings ?? new PhysicsSettings2D();
    }

    public PhysicsSettings2D Settings { get; }

    /// <summary>Draw every 2D collision shape each frame into the viewport's <see cref="DebugLines"/> (z = 0 plane, pixels).</summary>
    public bool DebugDrawEnabled { get; set; }

    /// <summary>Draw the joints (ADR 0211) even while <see cref="DebugDrawEnabled"/> is off; on, it draws them anyway.</summary>
    public bool DebugDrawJoints { get; set; }

    /// <summary>The tree whose ECS world's bodies it simulates; the tree sets it once it has a world.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The simulation; null while there was no body yet.</summary>
    public PhysicsSpace2D? Space { get; private set; }

    /// <summary>The tree's 2D physics server, registering a default one if there is none.</summary>
    public static PhysicsServer2D For(SceneTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Servers.Get<PhysicsServer2D>() is { } server)
            return server;
        server = new PhysicsServer2D();
        tree.Servers.Register(server);
        return server;
    }

    public void FixedStep(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Tree is not { WorldOrNull: { } world } tree)
            return;
        if (Space is null && EntityBodies2D.AnyIn(world))
            Space = new PhysicsSpace2D(tree.Root.World2D, world, Settings);
        if (!tree.EditMode || tree.Root.ResolvedSimulation == ViewportSimulation.Running) // the editor steps only a running simulation (G7.5)
            Space?.Step(delta);
    }

    /// <summary>Per frame (after transform sync): debug drawing.</summary>
    public void Process(in GameTime gameTime)
    {
        if (DebugDrawEnabled || DebugDrawJoints)
            Space?.DrawDebug(Tree!.Root.DebugLines, shapes: DebugDrawEnabled);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Tree = null;
        Space?.Dispose();
        Space = null;
    }
}
