namespace MainframeEngine;

/// <summary>
/// The 2D navigation server (Godot's <c>NavigationServer2D</c>): one <see cref="NavigationMap2D"/> per
/// <see cref="World2D"/>. Registered by the engine right after <see cref="PhysicsServer2D"/> (so its fixed step runs after
/// the physics step) and by <see cref="HeadlessHost"/>; unit tests get one from <see cref="For"/>. Maps sync after every
/// fixed step, or in <see cref="Process"/> on frames without one (edit mode, a paused tree); <see cref="Process"/> also
/// debug-draws. After each fixed step's sync it runs avoidance (G3.7) per map. Navigation never calls Box2D: bakes read collision through <see cref="PhysicsDirectSpaceState2D"/>.
/// </summary>
public sealed class NavigationServer2D : IFixedStepServer, IFrameServer
{
    private readonly Dictionary<World2D, NavigationMap2D> _maps = [];
    private readonly List<NavigationMap2D> _mapList = [];
    private readonly NavigationQueryWorkers _workers = new();
    private readonly PathAgents2D _pathAgents = new();
    private readonly WalkableEntities2D _walkable = new();
    private bool _syncedThisFrame;
    private bool _disposed;

    /// <summary>
    /// Draw every grid (outline, cells, solid and weighted cells) and every agent's path, next position and target into
    /// the viewports' <see cref="SceneViewport.DebugLines"/>, culled to the view. <see cref="EngineOptions.DebugNavigation"/>
    /// starts it on; the dev overlay's Physics panel and the editor's Visible Navigation toggle switch it.
    /// </summary>
    public bool DebugDrawEnabled { get; set; }

    public IReadOnlyList<NavigationMap2D> Maps => _mapList;

    /// <summary>
    /// G3.10: parallel lanes that run <see cref="NavigationMap2D.QueryPathAsync"/> requests on the engine's job workers
    /// (<see cref="Jobs"/>, #242; default a quarter of the processors, 1–4; each lane keeps its own search scratch; 0 runs
    /// them on the main thread at the next sync, with the same results). <c>project.mfproj</c>'s <c>navigation.workers</c>
    /// sets it in games.
    /// </summary>
    public int QueryWorkerCount
    {
        get => _workers.WorkerCount;
        set => _workers.WorkerCount = value;
    }

    /// <summary>
    /// G3.10: whether agents whose <see cref="NavigationAgent2D.PathMode"/> is <see cref="NavigationPathMode.ProjectDefault"/>
    /// path asynchronously (<c>project.mfproj</c>'s <c>navigation.asyncAgents</c>; default off).
    /// </summary>
    public bool AsyncAgentsByDefault { get; set; }

    /// <summary>The tree whose ECS world's agents this server moves; the tree sets it once it has a world.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The job system the query lanes run on (tests set a private one).</summary>
    internal JobScheduler QueryScheduler
    {
        get => _workers.Scheduler;
        set => _workers.Scheduler = value;
    }

    /// <summary>Async requests submitted and not delivered yet (all maps).</summary>
    public int PendingQueries => _workers.Pending;

    /// <summary>The tree's navigation server, registering a default one if there is none.</summary>
    public static NavigationServer2D For(SceneTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Servers.Get<NavigationServer2D>() is { } server)
            return server;
        server = new NavigationServer2D();
        tree.Servers.Register(server);
        return server;
    }

    /// <summary>The path an entity's agent follows, for its points and what they lie on; null when it has none. Do not change or keep it.</summary>
    public NavigationPath2D? PathOf(in Ecs.PathAgent2D agent)
    {
        var copy = agent;
        return _pathAgents.PathOf(ref copy);
    }

    internal PathAgents2D PathAgents => _pathAgents;

    /// <summary>The map of <paramref name="world"/>, created on first use.</summary>
    public NavigationMap2D GetMap(World2D world)
    {
        ArgumentNullException.ThrowIfNull(world);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (world.NavigationMap is { } existing)
            return existing;
        var map = new NavigationMap2D(world) { Workers = _workers, Server = this };
        world.NavigationMap = map;
        _maps.Add(world, map);
        _mapList.Add(map);
        return map;
    }

    /// <summary>The map of <paramref name="node"/>'s viewport (which also becomes the map's debug-draw viewport).</summary>
    internal NavigationMap2D MapOf(Node node)
    {
        var viewport = node.GetViewport() ?? throw new InvalidOperationException($"'{node.Name}' is not inside a viewport.");
        var map = GetMap(viewport.World2D);
        if (map.Viewport is null || !map.Viewport.IsInsideTree)
            map.Viewport = viewport;
        return map;
    }

    public void FixedStep(float delta)
    {
        SyncMaps();
        _syncedThisFrame = true;
        // Entities have no viewport: they are on the map of the tree's root, with its nodes.
        var entities = Tree?.WorldOrNull;
        if (entities is not null && _pathAgents.HasAgents(entities))
            _pathAgents.Step(entities, MapOf(Tree!.Root));
        // G3.7: avoidance after every map synced (an agent's signal handler may move its body or set a new target).
        var entityMap = entities is not null && AvoidanceSimulation2D.IsIn(entities) ? MapOf(Tree!.Root) : null;
        for (var i = 0; i < _mapList.Count; i++)
            _mapList[i].StepAvoidance(delta, ReferenceEquals(_mapList[i], entityMap) ? entities : null);
    }

    private void SyncMaps()
    {
        var world = Tree?.WorldOrNull;
        var entityMap = _walkable.IsIn(world) ? MapOf(Tree!.Root) : null;
        for (var i = 0; i < _mapList.Count; i++)
        {
            _mapList[i].Entities = ReferenceEquals(_mapList[i], entityMap) ? _walkable : null;
            _mapList[i].Sync();
        }
    }

    /// <summary>Per frame: syncs maps when no fixed step did; releases maps of worlds that left the tree; debug draws.</summary>
    public void Process(in GameTime gameTime)
    {
        if (!_syncedThisFrame)
            SyncMaps();
        _syncedThisFrame = false;

        for (var i = _mapList.Count - 1; i >= 0; i--)
        {
            var map = _mapList[i];
            if (!map.IsEmpty || map.Viewport is { IsInsideTree: true })
                continue;
            _maps.Remove(map.World);
            _mapList.RemoveAt(i);
            if (ReferenceEquals(map.World.NavigationMap, map))
                map.World.NavigationMap = null;
        }

        for (var i = 0; i < _mapList.Count; i++)
        {
            var map = _mapList[i];
            if (map.Viewport is not { IsInsideTree: true } viewport)
                continue;
            if (DebugDrawEnabled || NavigationDebugDraw.HasDebugAgents(map))
            {
                using var scope = NavigationMarkers.DebugDraw.Auto();
                NavigationDebugDraw.Draw(map, viewport, DebugDrawEnabled);
                if (DebugDrawEnabled && ReferenceEquals(viewport, Tree?.Root) && Tree.WorldOrNull is { } entities)
                    NavigationDebugDraw.DrawEntities(entities, this, viewport.DebugLines);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _workers.Dispose();
        Tree = null;
        foreach (var map in _mapList)
            if (ReferenceEquals(map.World.NavigationMap, map))
                map.World.NavigationMap = null;
        _mapList.Clear();
        _maps.Clear();
    }
}

/// <summary>The navigation profiler scopes (G10).</summary>
internal static class NavigationMarkers
{
    public static readonly ProfilerMarker Sync = new("Navigation sync", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker Query = new("Navigation query", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker Bake = new("Navigation bake", ProfilerCategory.Loading, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker Avoidance = new("Navigation avoidance", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker AvoidanceJob = new("Navigation avoidance job", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker PathAgents = new("Navigation path agents", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker PathAgentsJob = new("Navigation path agents job", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker AsyncWait = new("Navigation async wait", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker AsyncLane = new("Navigation async queries", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker DebugDraw = new("Navigation debug draw", ProfilerCategory.Render, ProfilerMarkerKind.Cpu, "", 0);
}
