namespace MainframeEngine;

/// <summary>
/// The 3D physics server (Jolt, ADR 0313): one <see cref="PhysicsSpace3D"/> per
/// <see cref="World3D"/>, created when the first collision object enters that world. Ticked by the scene tree's fixed
/// step (after <see cref="Node.OnPhysicsProcess"/>; frozen while paused); interpolates moving bodies for rendering;
/// draws collision shapes into the viewport's <see cref="DebugLines"/> when <see cref="DebugDrawEnabled"/>.
/// </summary>
/// <remarks>
/// <see cref="Engine"/> registers one with <see cref="EngineOptions.Physics3D"/>. Trees without one (tools, tests) get a
/// default server registered by <see cref="For"/> when the first body enters. Jolt is called only from
/// <c>Src/Physics/3D/Jolt</c>.
/// </remarks>
public sealed class PhysicsServer3D : IFixedStepServer, IFrameServer
{
    private readonly Dictionary<World3D, PhysicsSpace3D> _spaces = [];
    private readonly List<PhysicsSpace3D> _spaceList = [];
    private bool _disposed;

    public PhysicsServer3D(PhysicsSettings3D? settings = null)
    {
        Settings = settings ?? new PhysicsSettings3D();
    }

    /// <summary>Settings used for new spaces.</summary>
    public PhysicsSettings3D Settings { get; }

    /// <summary>Draw every collision shape each frame (Godot's "Visible Collision Shapes").</summary>
    public bool DebugDrawEnabled { get; set; }

    /// <summary>Draw the joints (ADR 0211) even while <see cref="DebugDrawEnabled"/> is off; on, it draws them anyway.</summary>
    public bool DebugDrawJoints { get; set; }

    /// <summary>The tree whose ECS world's bodies are in the space of its root; the tree sets it once it has a world.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The spaces created so far (one per world with physics objects).</summary>
    public IReadOnlyList<PhysicsSpace3D> Spaces => _spaceList;

    /// <summary>The tree's 3D physics server, registering a default one if there is none.</summary>
    public static PhysicsServer3D For(SceneTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Servers.Get<PhysicsServer3D>() is { } server)
            return server;
        server = new PhysicsServer3D();
        tree.Servers.Register(server);
        return server;
    }

    /// <summary>The space simulating <paramref name="world"/>, if one exists.</summary>
    public PhysicsSpace3D? FindSpace(World3D world) => _spaces.GetValueOrDefault(world);

    internal void AddObject(CollisionObject3D node) => SpaceOf(node).AddObject(node);

    internal JointRecord3D AddJoint(Joint3D node) => SpaceOf(node).AddJoint(node);

    private PhysicsSpace3D SpaceOf(Node3D node) =>
        SpaceOf(node.GetViewport() ?? throw new InvalidOperationException($"'{node.Name}' is not inside a viewport."));

    private PhysicsSpace3D SpaceOf(SceneViewport viewport)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_spaces.TryGetValue(viewport.World3D, out var space))
        {
            space = new PhysicsSpace3D(viewport, Settings);
            _spaces.Add(viewport.World3D, space);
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
        if (Tree?.WorldOrNull is { } entities && Tree.Root.World3D.PhysicsSpace?.Entities is null && EntityBodies3D.AnyIn(entities))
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
            _spaces.Remove(space.World3D);
            _spaceList.RemoveAt(i);
            space.Dispose();
        }

        if (!DebugDrawEnabled && !DebugDrawJoints)
            return;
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
