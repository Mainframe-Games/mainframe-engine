using System.Numerics;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2MathFunction;

namespace MainframeEngine;

/// <summary>A ray hit from <see cref="PhysicsDirectSpaceState2D.RayCast"/> (pixels).</summary>
/// <param name="Collider">The body hit: a collision object or a <see cref="TileMapLayer"/>; null for the body of an entity.</param>
/// <param name="Shape">The <see cref="CollisionShape2D"/> hit, when there is one.</param>
/// <param name="Position">Where it was hit.</param>
/// <param name="Normal">Of the surface there.</param>
/// <param name="Fraction">Where along <c>from → to</c> the hit is (0..1).</param>
public readonly record struct RayHit2D(Node2D? Collider, CollisionShape2D? Shape, Vector2 Position, Vector2 Normal, float Fraction)
{
    /// <summary>The entity whose <see cref="Body2D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }
}

/// <summary>The first contact of a swept shape from <see cref="PhysicsDirectSpaceState2D.ShapeCast"/> (pixels).</summary>
/// <param name="Collider">The body hit: a collision object or a <see cref="TileMapLayer"/>; null for the body of an entity.</param>
/// <param name="Shape">The <see cref="CollisionShape2D"/> hit, when there is one.</param>
/// <param name="Position">Where it was hit.</param>
/// <param name="Normal">Of the surface there (zero when the shape starts overlapping).</param>
/// <param name="Fraction">How much of the motion (0..1) comes before the contact.</param>
public readonly record struct ShapeCastHit2D(Node2D? Collider, CollisionShape2D? Shape, Vector2 Position, Vector2 Normal, float Fraction)
{
    /// <summary>The entity whose <see cref="Body2D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }
}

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
    public bool RayCast(Vector2 from, Vector2 to, out RayHit2D hit, uint collisionMask = CollisionLayers.All, CollisionObject2D? exclude = null) =>
        RayCast(from, to, out hit, collisionMask, IdOf(exclude));

    /// <summary>As above, skipping the body of an entity.</summary>
    public bool RayCast(Vector2 from, Vector2 to, Entity exclude, out RayHit2D hit, uint collisionMask = CollisionLayers.All) =>
        RayCast(from, to, out hit, collisionMask, IdOf(exclude));

    private bool RayCast(Vector2 from, Vector2 to, out RayHit2D hit, uint mask, B2BodyId exclude)
    {
        hit = default;
        return _world.PhysicsSpace is { } space && space.RayCast(from, to, out hit, mask, exclude);
    }

    private static B2BodyId IdOf(CollisionObject2D? node) => node?.Record?.Body ?? default;

    private B2BodyId IdOf(Entity entity) => _world.PhysicsSpace?.Entities?.BodyOf(entity) ?? default;

    /// <summary>Sweeps <paramref name="shape"/> (convex) placed by <paramref name="from"/> along <paramref name="motion"/>.</summary>
    public bool ShapeCast(Shape2D shape, in Transform2D from, Vector2 motion, out ShapeCastHit2D hit,
        uint collisionMask = CollisionLayers.All, CollisionObject2D? exclude = null) =>
        ShapeCast(shape, from, motion, out hit, collisionMask, IdOf(exclude));

    /// <summary>As above, skipping the body of an entity.</summary>
    public bool ShapeCast(Shape2D shape, in Transform2D from, Vector2 motion, Entity exclude, out ShapeCastHit2D hit,
        uint collisionMask = CollisionLayers.All) => ShapeCast(shape, from, motion, out hit, collisionMask, IdOf(exclude));

    private bool ShapeCast(Shape2D shape, in Transform2D from, Vector2 motion, out ShapeCastHit2D hit, uint mask, B2BodyId exclude)
    {
        ArgumentNullException.ThrowIfNull(shape);
        hit = default;
        if (_world.PhysicsSpace is not { } space)
            return false;
        return space.ShapeCast(MakeProxy(space, shape, from), motion, out hit, mask, exclude);
    }

    /// <summary>Adds the bodies overlapping <paramref name="shape"/> at <paramref name="transform"/> to <paramref name="results"/>.</summary>
    public int IntersectShape(Shape2D shape, in Transform2D transform, List<Node2D> results,
        uint collisionMask = CollisionLayers.All, CollisionObject2D? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        if (_world.PhysicsSpace is not { } space)
            return 0;
        return space.IntersectShape(MakeProxy(space, shape, transform), results, collisionMask, IdOf(exclude));
    }

    /// <summary>
    /// Adds the entities whose bodies overlap <paramref name="shape"/> to <paramref name="results"/>, as above for nodes: call both when
    /// there are bodies of both.
    /// </summary>
    public int IntersectShape(Shape2D shape, in Transform2D transform, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        return _world.PhysicsSpace is { } space ? space.IntersectShape(MakeProxy(space, shape, transform), results, collisionMask) : 0;
    }

    /// <summary>Adds the bodies containing <paramref name="point"/> to <paramref name="results"/>.</summary>
    public int IntersectPoint(Vector2 point, List<Node2D> results, uint collisionMask = CollisionLayers.All, CollisionObject2D? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        return _world.PhysicsSpace is { } space ? space.IntersectPoint(point, results, collisionMask, IdOf(exclude)) : 0;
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
/// The 2D physics server (Box2D.NET 3.1, a C# port of Box2D v3): one <see cref="PhysicsSpace2D"/> per
/// <see cref="World2D"/>. Nodes work in pixels; the server converts with <see cref="PhysicsSettings2D.PixelsPerMeter"/>.
/// Same lifecycle as <see cref="PhysicsServer3D"/>. Box2D steps single-threaded.
/// </summary>
public sealed class PhysicsServer2D : IFixedStepServer, IFrameServer
{
    private readonly Dictionary<World2D, PhysicsSpace2D> _spaces = [];
    private readonly List<PhysicsSpace2D> _spaceList = [];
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

    /// <summary>The tree whose ECS world's bodies are in the space of its root; the tree sets it once it has a world.</summary>
    internal SceneTree? Tree { get; set; }

    public IReadOnlyList<PhysicsSpace2D> Spaces => _spaceList;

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

    public PhysicsSpace2D? FindSpace(World2D world) => _spaces.GetValueOrDefault(world);

    internal void AddObject(CollisionObject2D node) => SpaceOf(node).AddObject(node);

    internal JointRecord2D AddJoint(Joint2D node) => SpaceOf(node).AddJoint(node);

    /// <summary>The static chunk bodies of a tile map layer in its viewport's space (removed with <see cref="TileBodies2D.Dispose"/>).</summary>
    internal TileBodies2D AddTileLayer(TileMapLayer layer) => SpaceOf(layer).AddTileLayer(layer);

    private PhysicsSpace2D SpaceOf(Node2D node) =>
        SpaceOf(node.GetViewport() ?? throw new InvalidOperationException($"'{node.Name}' is not inside a viewport."));

    private PhysicsSpace2D SpaceOf(SceneViewport viewport)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_spaces.TryGetValue(viewport.World2D, out var space))
        {
            space = new PhysicsSpace2D(viewport, Settings);
            _spaces.Add(viewport.World2D, space);
            _spaceList.Add(space);
        }

        return space;
    }

    // In edit mode (the editor) only the spaces of a running simulation step and interpolate (G7.5); in a game, all of them.
    private static bool Steps(SceneViewport viewport) =>
        viewport.Tree is not { EditMode: true } || viewport.ResolvedSimulation == ViewportSimulation.Running;

    // Index loops: a signal handler may add the first body of another viewport (a new space) mid-step.

    public void BeforeFixedSteps()
    {
        for (var i = 0; i < _spaceList.Count; i++)
        {
            if (Steps(_spaceList[i].Viewport))
                _spaceList[i].BeforeFixedSteps();
        }
    }

    public void FixedStep(float delta)
    {
        // Entities have no viewport: they are in the space of the tree's root, with its nodes.
        if (Tree?.WorldOrNull is { } entities && Tree.Root.World2D.PhysicsSpace?.Entities is null && EntityBodies2D.AnyIn(entities))
            SpaceOf(Tree.Root).AddEntities(entities);

        // Several worlds step one at a time.
        for (var i = 0; i < _spaceList.Count; i++)
        {
            if (Steps(_spaceList[i].Viewport))
                _spaceList[i].Step(delta);
        }
    }

    public void AfterFixedSteps(float interpolationFraction)
    {
        for (var i = 0; i < _spaceList.Count; i++)
        {
            if (Steps(_spaceList[i].Viewport))
                _spaceList[i].AfterFixedSteps(interpolationFraction);
        }
    }

    /// <summary>Per frame (after transform sync): releases spaces of viewports that left the tree; debug drawing.</summary>
    public void Process(in GameTime gameTime)
    {
        for (var i = _spaceList.Count - 1; i >= 0; i--)
        {
            var space = _spaceList[i];
            if (space.ObjectCount > 0 || space.Viewport.IsInsideTree)
                continue;
            _spaces.Remove(space.World2D);
            _spaceList.RemoveAt(i);
            space.Dispose();
        }

        if (!DebugDrawEnabled && !DebugDrawJoints)
        {
            // Layers with CollisionVisibilityMode.ForceShow draw their shapes anyway.
            for (var i = 0; i < _spaceList.Count; i++)
                if (_spaceList[i].HasForcedTileDebug)
                    _spaceList[i].DrawDebug(_spaceList[i].Viewport.DebugLines, shapes: false);
            return;
        }
        for (var i = 0; i < _spaceList.Count; i++)
            _spaceList[i].DrawDebug(_spaceList[i].Viewport.DebugLines, shapes: DebugDrawEnabled);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Tree = null;
        foreach (var space in _spaceList)
            space.Dispose();
        _spaceList.Clear();
        _spaces.Clear();
    }
}
