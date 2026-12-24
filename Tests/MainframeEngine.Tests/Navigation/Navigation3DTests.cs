using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>
/// G3.11: <see cref="NavigationServer3D"/>, <see cref="WalkableGrid3D"/> (the XZ grid at a height, baked from 3D static
/// bodies) and <see cref="PathAgent3D"/> — sync, queries, heights, the bake's box, agents walking a
/// <see cref="Character3D"/> round a wall, the debug draw, and the allocation gate's 3D case (<b>0 bytes</b>).
/// </summary>
public sealed class Navigation3DTests : IDisposable
{
    private readonly SceneTree _tree;
    private readonly NavigationServer3D _navigation = new();
    private readonly Node3D _scene = new() { Name = "Scene" };

    public Navigation3DTests()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        servers.Register(_navigation);
        _tree = new SceneTree(servers);
        _tree.ChangeScene(_scene);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }

    private NavigationMap3D Map => _navigation.GetMap(_tree.Root.World3D);

    private void Run(int frames)
    {
        var time = new GameTime { DeltaTime = 1f / 60f };
        for (var i = 0; i < frames; i++)
            _tree.Tick(time);
    }

    private T Add<T>(T node) where T : Node
    {
        _scene.AddChild(node);
        return node;
    }

    private StaticBody3D AddBox(Vector3 centre, Vector3 size, string name = "Box")
    {
        var body = Add(new StaticBody3D { Name = name, Position = centre });
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        return body;
    }

    private World World => _tree.World;

    private Entity Solid(Vector3 centre, Vector3 size) =>
        World.Spawn(new LocalTransform(centre), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));

    private Entity Ground(out NavigationGridData cells, float height = 0f)
    {
        Solid(new Vector3(10, height - 0.5f, 6), new Vector3(30, 1, 20));
        Solid(new Vector3(10.5f, height + 1f, 4.5f), new Vector3(1, 2, 9));
        cells = new NavigationGridData { Region = new Rect2I(0, 0, 20, 12) };
        var grid = World.Spawn(new LocalTransform(new Vector3(0, height, 0)), new WalkableGrid3D(ResourceHandle.Of(cells), Vector2.One), new GridBake());
        Assert.True(GroundBaker.Bake(World, grid, out var error), error);
        Run(1);
        return grid;
    }

    // A 20 × 12 m grid of 1 m cells at the origin, a floor slab under it, a wall across x = 10 from z = 0 to 9.
    private NavigationGrid3D Level(float height = 0f)
    {
        AddBox(new Vector3(10, height - 0.5f, 6), new Vector3(30, 1, 20), "Floor");
        AddBox(new Vector3(10.5f, height + 1f, 4.5f), new Vector3(1, 2, 9), "Wall");
        var grid = Add(new NavigationGrid3D { Name = "Grid", Position = new Vector3(0, height, 0), Region = new Rect2I(0, 0, 20, 12) });
        Run(1);
        Assert.True(grid.Bake());
        Run(1);
        return grid;
    }

    [Fact]
    public void TheBakeMarksCellsUnderStaticBodiesButNotTheFloor()
    {
        var grid = Level();
        Assert.Equal(9, grid.Data!.SolidCount); // the wall's cells (10, 0..8); the floor is below AgentMaxClimb
        Assert.True(grid.Grid.IsPointSolid(new Vector2I(10, 4)));
        Assert.False(grid.Grid.IsPointSolid(new Vector2I(10, 9)));
        Assert.False(grid.IsBakeOutOfDate());

        var low = AddBox(new Vector3(3.5f, 0.1f, 3.5f), new Vector3(1, 0.2f, 1), "Step"); // under the climb height
        var high = AddBox(new Vector3(5.5f, 3f, 3.5f), new Vector3(1, 1, 1), "Shelf");     // above the agent
        Run(1);
        Assert.False(grid.IsBakeOutOfDate()); // neither is in the agent's height band
        _scene.GetNode<StaticBody3D>("Wall").Position = new Vector3(12.5f, 1f, 4.5f);
        Run(1);
        Assert.True(grid.IsBakeOutOfDate());
        Assert.True(grid.Bake());
        Run(1);
        Assert.False(grid.Grid.IsPointSolid(new Vector2I(3, 3)));
        Assert.False(grid.Grid.IsPointSolid(new Vector2I(5, 3)));
        grid.AgentRadius = 0.6f; // grows each box into the neighbouring cells
        Assert.True(grid.Bake());
        Run(1);
        Assert.True(grid.Grid.IsPointSolid(new Vector2I(11, 4)));
        Assert.True(grid.Grid.IsPointSolid(new Vector2I(13, 4)));
        Assert.False(grid.Grid.IsPointSolid(new Vector2I(10, 4)));
        low.QueueFree();
        high.QueueFree();
    }

    [Fact]
    public void ABakeOfEntitiesMarksWhatIsInTheWay()
    {
        var grid = Ground(out var cells);
        Assert.Equal(9, cells.SolidCount); // the wall's cells (10, 0..8); the floor is below AgentMaxClimb
        Assert.True(cells.IsCellSolid(new Vector2I(10, 4)));
        Assert.False(cells.IsCellSolid(new Vector2I(10, 9)));

        Solid(new Vector3(3.5f, 0.1f, 3.5f), new Vector3(1, 0.2f, 1)); // stepped over
        Solid(new Vector3(5.5f, 3f, 3.5f), Vector3.One); // walked under
        World.Spawn(new LocalTransform(new Vector3(7.5f, 0.5f, 3.5f)), new Body3D(), new Collider3D(new BoxShape3D { Size = Vector3.One })); // it moves
        Assert.True(GroundBaker.Bake(World, grid, out _));
        Assert.Equal(9, cells.SolidCount);
        World.Get<GridBake>(grid) = new GridBake { AgentRadius = 0.6f, AgentHeight = 3f }; // which grows each into its neighbours
        Assert.True(GroundBaker.Bake(World, grid, out _));
        Assert.True(cells.IsCellSolid(new Vector2I(9, 4)) && cells.IsCellSolid(new Vector2I(11, 4)));
        Assert.True(cells.IsCellSolid(new Vector2I(5, 3)));
        Assert.False(cells.IsCellSolid(new Vector2I(8, 4)));
    }

    [Fact]
    public void QueriesRunOnThePlaneAtTheGridsHeight()
    {
        var grid = Ground(out _, height: 2f);
        var path = new NavigationPath3D();
        var status = Map.QueryPath(new NavigationPathQuery3D(new Vector3(2.5f, 2f, 2.5f), new Vector3(17.5f, 2f, 2.5f)), path);
        Assert.Equal(GridPathStatus.Found, status);
        Assert.Equal(new Vector3(2.5f, 2f, 2.5f), path.Points[0]);
        Assert.Equal(new Vector3(17.5f, 2f, 2.5f), path.Points[^1]);
        Assert.All(path.Points.ToArray(), p => Assert.Equal(2f, p.Y));
        Assert.Contains(path.Points.ToArray(), p => p.Z >= 9f); // round the end of the wall
        Assert.All(path.OwnerEntities.ToArray(), o => Assert.Equal(grid, o));

        Assert.Equal(new Vector3(9.5f, 2f, 4.5f), Map.GetClosestPoint(new Vector3(10.4f, 5f, 4.5f))); // the wall's cell: the nearest open one
        Assert.Equal(GridPathStatus.InvalidPoint, Map.QueryPath(new NavigationPathQuery3D(new Vector3(-5, 0, 0), new Vector3(5, 0, 5)), path));
    }

    [Fact]
    public void EditsAndMovesApplyAtTheNextSync()
    {
        var grid = Ground(out var cells);
        var gap = new Vector3(10.5f, 0, 9.5f);
        var iteration = Map.IterationId;
        cells.SetCellSolid(new Vector2I(10, 9), true);
        Assert.Equal(gap, Map.GetClosestPoint(gap));
        Run(1);
        Assert.NotEqual(gap, Map.GetClosestPoint(gap));
        Assert.True(Map.IterationId > iteration);

        iteration = Map.IterationId;
        World.Get<LocalTransform>(grid).Translation.Y = 1f;
        Run(1);
        Assert.True(Map.IterationId > iteration);
        Assert.Equal(new Vector3(3.5f, 1f, 3.5f), Map.GetClosestPoint(new Vector3(3.5f, 0, 3.5f)));
        iteration = Map.IterationId;
        Run(2);
        Assert.Equal(iteration, Map.IterationId); // nothing changed: no new iteration
    }

    [Fact]
    public void ACharacterWalksRoundTheWallToTheTarget()
    {
        Ground(out _);
        PathCharacterSystems.AddSystems(_tree.Schedules);
        var body = PathCharacterSystems.Spawn(World, new Vector3(2.5f, 1f, 2.5f), new Vector3(17.5f, 0f, 2.5f), radius: 0.4f, height: 2f);
        var furthest = 0f;
        for (var i = 0; i < 60 * 20 && World.Read<PathAgent3D>(body).State != PathAgentState.Arrived; i++)
        {
            Run(1);
            furthest = MathF.Max(furthest, World.Read<LocalTransform>(body).Translation.Z);
        }

        var at = World.Read<LocalTransform>(body).Translation;
        Assert.True(World.Read<PathAgent3D>(body).State == PathAgentState.Arrived, $"at {at}");
        Assert.True(furthest > 8.5f, "went round the wall's end");
        Assert.InRange(at.Y, 0.9f, 1.1f); // stayed on the floor
    }

    [Fact]
    public void AgentsRepathWhenACellIsBlocked()
    {
        Ground(out var cells);
        var agent = World.Spawn(new LocalTransform(new Vector3(2.5f, 0, 10.5f)), new PathAgent3D(new Vector3(17.5f, 0, 10.5f)));
        Run(1);
        Assert.Equal(GridPathStatus.Found, _navigation.PathOf(World.Read<PathAgent3D>(agent))!.Status);
        for (var z = 9; z < 12; z++)
            cells.SetCellSolid(new Vector2I(10, z), true); // the gap closes
        Run(1);
        Assert.Equal(GridPathStatus.Partial, _navigation.PathOf(World.Read<PathAgent3D>(agent))!.Status);
    }

    [Fact]
    public void TheDebugDrawShowsGridsAndPaths()
    {
        Ground(out _);
        World.Spawn(new LocalTransform(new Vector3(2.5f, 0, 2.5f)), new PathAgent3D(new Vector3(17.5f, 0, 2.5f)));
        Run(1);
        var lines = _tree.Root.DebugLines;
        lines.Clear();
        Run(1);
        Assert.Equal(0, lines.LineCount);
        _navigation.DebugDrawEnabled = true;
        Run(1);
        Assert.True(lines.LineCount >= 3 + 4 + 9 * 6, $"{lines.LineCount} lines"); // the path, the outline, each solid cell's outline and cross
    }

    [Fact]
    public void SixtyFourAgentsAllocateNothing()
    {
        using var alone = new JobScheduler(0, "Navigation test");
        _navigation.PathAgents.Scheduler = alone; // the paths of other tests are not looked for on this thread
        _navigation.DebugDrawEnabled = true;
        Ground(out var cells);
        PathWalkSystems.AddSystems(_tree.Schedules);
        var agents = new Entity[64];
        for (var i = 0; i < agents.Length; i++)
            agents[i] = World.Spawn(new LocalTransform(new Vector3(0.5f + i % 8 * 0.5f, 0, 0.5f + i / 8 * 1.4f)), new PathAgent3D { TargetRepathDistance = 1f });
        var tick = 0;
        void Tick()
        {
            for (var i = 0; i < agents.Length; i++)
            {
                var angle = (tick % 300) / 300f * MathF.Tau + i;
                World.Get<PathAgent3D>(agents[i]).Target = new Vector3(10 + MathF.Cos(angle) * (4f + i * 0.08f), 0, 6 + MathF.Sin(angle) * 4f);
            }

            if (tick % 30 == 0)
                cells.SetCellSolid(new Vector2I(15, 6), tick / 30 % 2 == 0);
            Run(1);
            _tree.Root.DebugLines.Clear();
            tick++;
        }

        for (var i = 0; i < 600; i++)
            Tick();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 300; i++)
                Tick();
        }));
        Assert.Contains(agents, a => _navigation.PathOf(World.Read<PathAgent3D>(a))?.Count > 2);
    }
}

/// <summary>Characters that go where their agent says, on their feet.</summary>
internal static partial class PathCharacterSystems
{
    public static Entity Spawn(World world, Vector3 at, Vector3 target, float radius, float height)
    {
        var body = world.Spawn(new LocalTransform(at), new Body3D(BodyMode.Kinematic), new Collider3D(new CapsuleShape3D { Radius = radius, Height = height }), default(BodyVelocity3D), new Character3D());
        world.Add(body, new PathAgent3D(target) { HeightOffset = height / 2f, PathDesiredDistance = 0.5f, TargetDesiredDistance = 0.4f });
        return body;
    }

    [System(Schedule.FixedUpdate)]
    private static void Walk(ref BodyVelocity3D velocity, in LocalTransform transform, in PathAgent3D agent, in Character3D character, Res<ScheduleTime> time)
    {
        var to = (agent.Next - transform.Translation) * new Vector3(1, 0, 1);
        var along = agent.State == PathAgentState.Following && to.LengthSquared() > 1e-6f ? Vector3.Normalize(to) * 4f : Vector3.Zero;
        velocity.Linear = along with { Y = velocity.Linear.Y - 9.8f * time.Value.Delta };
    }

    [System(Schedule.FixedUpdate)]
    private static void Walk2D(ref BodyVelocity2D velocity, in LocalTransform2D transform, in PathAgent2D agent, in Character2D character) =>
        velocity.Linear = agent.State == PathAgentState.Following ? transform.Translation.DirectionTo(agent.Next) * 160f : Vector2.Zero;
}
