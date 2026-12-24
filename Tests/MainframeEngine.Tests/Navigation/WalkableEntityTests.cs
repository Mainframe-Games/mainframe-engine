using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;
using static MainframeEngine.Tests.Navigation.NavigationMeshQueryTests;
using static MainframeEngine.Tests.Navigation.NavigationPolygonBuilderTests;

namespace MainframeEngine.Tests.Navigation;

/// <summary>Areas, grids, links and walls of entities on the map (ADR 0366, docs/navigation/navigation.md#ground-of-entities), beside those of nodes.</summary>
public sealed class WalkableEntityTests
{
    private static readonly Vector2 s_from = new(50, 50);
    private static readonly Vector2 s_to = new(650, 50);

    private static Entity Area(NavigationHarness h, NavigationPolygon mesh, Vector2 at = default) =>
        h.Tree.World.Spawn(new LocalTransform2D(at), new WalkableArea2D(ResourceHandle.Of(mesh)));

    private static NavigationPath2D Path(NavigationHarness h, Vector2 from, Vector2 to)
    {
        var path = new NavigationPath2D();
        h.Map.QueryPath(new NavigationPathQuery2D(from, to), path);
        return path;
    }

    /// <summary>What entities do is drawn as what nodes do in the same place, and costs no memory.</summary>
    [Fact]
    public void TheDebugDrawShowsEntitiesAsItDoesNodes()
    {
        using var nodes = new NavigationHarness(physics: false);
        nodes.AddGrid(20, 10);
        var avoider = nodes.AddAvoider(s_from, s_to, radius: 10f);
        avoider.FollowPath = true;
        avoider.Agent.TargetPosition = s_to;
        nodes.AddBox(new Vector2(300, 100), new Vector2(340, 140));
        nodes.Add(new NavigationObstacle2D { Position = new Vector2(400, 200), Radius = 14f });

        using var entities = new NavigationHarness(physics: false);
        entities.AddGrid(20, 10);
        var world = entities.Tree.World;
        PathWalkSystems.AddSystems(entities.Tree.Schedules);
        world.Spawn(new LocalTransform2D(s_from), new PathAgent2D(s_to), new AvoidanceAgent2D(10f, 100f), new AvoidanceVelocity2D { Preferred = new Vector2(10f, 0f) });
        var box = new NavigationPolygon { Outlines = [[new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)]] };
        world.Spawn(new LocalTransform2D(new Vector2(320, 120)), new AvoidanceObstacle2D { Outline = ResourceHandle.Of(box) });
        world.Spawn(new LocalTransform2D(new Vector2(400, 200)), new AvoidanceObstacle2D(14f));

        var counts = new int[2];
        foreach (var (h, i) in new[] { (nodes, 0), (entities, 1) })
        {
            h.Navigation.DebugDrawEnabled = true;
            h.Run(3);
            h.Tree.Root.DebugLines.Clear();
            h.Run(1);
            counts[i] = h.Tree.Root.DebugLines.LineCount;
        }

        Assert.Equal(counts[0], counts[1]);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                entities.Tree.Root.DebugLines.Clear();
                entities.Run(1);
            }
        }));
    }

    [Fact]
    public void AnAgentWalksRoundTheWallOverALinkOfEntities()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var hall = Area(h, Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)));
        var island = Area(h, Mesh(Box(0, 0, 200, 200)), new Vector2(500, 0));
        var ferry = world.Spawn(new LocalTransform2D(new Vector2(290, 100)), new PathLink2D(Vector2.Zero, new Vector2(220, 0)));
        var agent = world.Spawn(new LocalTransform2D(s_from), new PathAgent2D(s_to));
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        h.Run(1);
        Assert.True(h.Map.IsLinkConnected(ferry));
        var path = h.Navigation.PathOf(world.Read<PathAgent2D>(agent))!;
        Assert.Equal([s_from, new(100, 150), new(200, 150), new(290, 100), new(510, 100), s_to], path.Points.ToArray());
        Assert.Equal([hall, hall, hall, ferry, ferry, island], path.OwnerEntities.ToArray());
        Assert.All(path.Owners.ToArray(), Assert.Null);

        var crossing = 0;
        for (var i = 0; i < 600 && world.Read<PathAgent2D>(agent).State == PathAgentState.Following; i++)
        {
            h.Run(1);
            var now = world.Read<PathAgent2D>(agent);
            if (now.Link.IsNull)
                continue;
            Assert.Equal((ferry, new Vector2(510, 100)), (now.Link, now.Next));
            crossing++;
        }

        Assert.Equal(PathAgentState.Arrived, world.Read<PathAgent2D>(agent).State);
        Assert.InRange(crossing, 40, 60); // 220 px at 4 px a step
        Assert.True(world.Read<PathAgent2D>(agent).Link.IsNull);
        world.Get<PathLink2D>(ferry).Enabled = false;
        h.Run(1);
        Assert.Equal(GridPathStatus.Partial, Path(h, s_from, s_to).Status);
    }

    [Fact]
    public void AreasJoinThoseOfNodesAndFollowEveryChange()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var node = AddRegion(h, Mesh(Box(0, 0, 100, 100)), name: "Node");
        var mesh = Mesh(Box(0, 0, 100, 100));
        var area = Area(h, mesh, new Vector2(100, 0));
        h.Run(1);
        var path = Path(h, new Vector2(10, 50), new Vector2(190, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        Assert.Equal((node, Entity.Null), (path.Owners[0], path.OwnerEntities[0]));
        Assert.Equal(area, path.OwnerEntities[^1]);

        var iteration = h.Map.IterationId;
        h.Run(5);
        Assert.Equal(iteration, h.Map.IterationId); // nothing changed

        void Changes(Action change, GridPathStatus expected)
        {
            var before = h.Map.IterationId;
            change();
            h.Run(1);
            Assert.Equal(before + 1, h.Map.IterationId);
            Assert.Equal(expected, Path(h, new Vector2(10, 50), new Vector2(190, 50)).Status);
        }

        Changes(() => world.Get<LocalTransform2D>(area).Translation = new Vector2(130, 0), GridPathStatus.Partial);
        Changes(() => world.Get<LocalTransform2D>(area).Translation = new Vector2(100, 0), GridPathStatus.Found);
        Changes(() => world.Get<WalkableArea2D>(area).Layers = 2, GridPathStatus.Partial);
        Changes(() => world.Get<WalkableArea2D>(area).Layers = 1, GridPathStatus.Found);
        Changes(() => mesh.Outlines = [], GridPathStatus.Found);
        Changes(() => mesh.ClearPolygons(), GridPathStatus.Partial);
        Changes(() => world.Get<WalkableArea2D>(area).Mesh = ResourceHandle.Of(Mesh(Box(0, 0, 100, 100))), GridPathStatus.Found);
        Changes(() => world.Despawn(area), GridPathStatus.Partial);
        iteration = h.Map.IterationId;
        h.Run(3);
        Assert.Equal(iteration, h.Map.IterationId);
    }

    [Fact]
    public void AGridHasWallsAndDoorsThatCodeOpens()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var cells = new NavigationGridData { Region = new Rect2I(0, 0, 20, 10) };
        for (var y = 0; y < 10; y++)
            cells.SetCellSolid(new Vector2I(10, y), true);
        var grid = world.Spawn(new LocalTransform2D(new Vector2(1000, 0)), new WalkableGrid2D(ResourceHandle.Of(cells), new Vector2(32)));
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        var agent = world.Spawn(new LocalTransform2D(new Vector2(1016, 16)), new PathAgent2D(new Vector2(1624, 16)));
        h.Run(300);
        Assert.Equal(PathAgentState.Ended, world.Read<PathAgent2D>(agent).State);

        var component = world.Read<WalkableGrid2D>(grid);
        var door = component.CellAt(new Vector2(1000, 0), new Vector2(1000 + 10 * 32 + 5, 165));
        Assert.Equal(new Vector2I(10, 5), door);
        Assert.Equal(new Vector2(1336, 176), component.CenterOf(new Vector2(1000, 0), door));
        var version = cells.Version;
        cells.SetCellSolid(door, false);
        cells.SetCellSolid(door, false);
        Assert.Equal(version + 1, cells.Version);
        world.Get<PathAgent2D>(agent).Target += new Vector2(0, 1); // one at its end has stopped to look
        h.Run(400);
        Assert.Equal(PathAgentState.Arrived, world.Read<PathAgent2D>(agent).State);
        var path = Path(h, new Vector2(1016, 16), new Vector2(1624, 16));
        Assert.Equal((GridPathStatus.Found, grid), (path.Status, path.OwnerEntities[0]));
        Assert.Contains(door, path.Cells.ToArray());

        world.Get<LocalTransform2D>(grid).Translation = Vector2.Zero;
        h.Run(1);
        Assert.Equal(GridPathStatus.InvalidPoint, Path(h, new Vector2(1016, 16), new Vector2(1624, 16)).Status);
        Assert.Equal(GridPathStatus.Found, Path(h, new Vector2(16, 16), new Vector2(624, 16)).Status);
    }

    [Fact]
    public void EditedCellsAreWrittenWhenTheyAreRead()
    {
        var data = new NavigationGridData { Region = new Rect2I(-2, 0, 8, 4) };
        data.SetCellSolid(new Vector2I(-1, 1), true);
        data.SetCellWeight(new Vector2I(3, 2), 2.5f);
        Assert.Equal((2.5f, 1f), (data.GetCellWeight(new Vector2I(3, 2)), data.GetCellWeight(new Vector2I(2, 2))));
        var copy = new NavigationGridData { Region = data.Region, Solid = data.Solid, Weights = data.Weights, SolidCount = data.SolidCount, WeightedCount = data.WeightedCount };
        Assert.Equal((1, 1), (copy.SolidCount, copy.WeightedCount));
        foreach (var from in new[] { data, copy })
        {
            var grid = new AStarGrid2D { Region = data.Region };
            grid.Update();
            Assert.True(from.TryApply(grid, out _));
            Assert.Equal((1, true, 2.5f), (grid.SolidCount, grid.IsPointSolid(new Vector2I(-1, 1)), grid.GetPointWeightScale(new Vector2I(3, 2))));
        }

        copy.SetCellSolid(new Vector2I(-1, 1), false);
        Assert.Equal("", copy.Solid);
        Assert.Equal(data.Weights, copy.Weights);
        copy.Solid = data.Solid;
        Assert.True(copy.IsCellSolid(new Vector2I(-1, 1)));
    }

    [Fact]
    public void AgentsKeepClearOfAWallAsOfTheNodes()
    {
        static List<Vector2> Run(bool entity)
        {
            using var h = new NavigationHarness(physics: false);
            var walker = h.AddAvoider(new Vector2(0, 5), new Vector2(300, 5));
            if (entity)
            {
                var outline = new NavigationPolygon { Outlines = [[new(-20, -30), new(20, -30), new(20, 30), new(-20, 30)]] };
                h.Tree.World.Spawn(new LocalTransform2D(new Vector2(150, 20), 0.2f, new Vector2(1.5f)), new AvoidanceObstacle2D(0f) { Outline = ResourceHandle.Of(outline) });
            }
            else
            {
                h.Add(new NavigationObstacle2D { Position = new Vector2(150, 20), Rotation = 0.2f, Scale = new Vector2(1.5f), Vertices = [new(-20, -30), new(20, -30), new(20, 30), new(-20, 30)] });
            }

            var places = new List<Vector2>();
            for (var i = 0; i < 300; i++)
            {
                h.Run(1);
                places.Add(walker.GlobalPosition);
            }

            return places;
        }

        var expected = Run(entity: false);
        Assert.Contains(expected, p => p.Y < 0f); // round it
        Assert.All(expected.Zip(Run(entity: true)), pair => Assert.True(Vector2.Distance(pair.First, pair.Second) < 0.01f));
    }

    [Fact]
    public void MovingGroundAllocatesNothing()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var area = Area(h, Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)));
        var cells = new NavigationGridData { Region = new Rect2I(0, 0, 40, 40) };
        world.Spawn(new LocalTransform2D(new Vector2(2000, 0)), new WalkableGrid2D(ResourceHandle.Of(cells), new Vector2(32)));
        world.Spawn(new LocalTransform2D(s_from), new PathAgent2D(new Vector2(250, 50)));
        var open = false;
        void Move()
        {
            for (var i = 0; i < 60; i++)
            {
                world.Get<LocalTransform2D>(area).Translation.X = i % 7;
                cells.SetCellSolid(new Vector2I(3, 3), open = !open);
                h.Run(1);
            }
        }

        Move();
        Assert.Equal(0, AllocationGate.SmallestWindow(Move));
    }

    [Fact]
    public void ASceneOfNodesConvertsWithItsNavigation()
    {
        var root = new Node2D { Name = "Level" };
        root.AddChild(new NavigationRegion2D { Name = "Hall", Position = new Vector2(5, 6), NavigationPolygon = Mesh(Box(0, 0, 100, 100)), NavigationLayers = 3, EnterCost = 2f, TravelCost = 4f, UseEdgeConnections = false });
        root.AddChild(new NavigationLink2D { Name = "Ferry", StartPosition = new Vector2(1, 2), EndPosition = new Vector2(3, 4), Bidirectional = false });
        root.AddChild(new NavigationGrid2D { Name = "Grid", Region = new Rect2I(0, 0, 9, 8), CellSize = new Vector2(16), Heuristic = GridHeuristic.Manhattan });
        root.AddChild(new NavigationObstacle2D { Name = "Pond", Radius = 7f, Vertices = [new(0, 0), new(10, 0), new(10, 10)] });
        var body = new CharacterBody2D { Name = "Chaser" };
        body.AddChild(new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D() });
        body.AddChild(new NavigationAgent2D { Name = "Agent", PathDesiredDistance = 5f, AvoidanceEnabled = true, Radius = 12f, MaxSpeed = 90f });
        root.AddChild(body);
        var scene = NodeTwins.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var ids = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        var area = world.Read<WalkableArea2D>(ids["Hall"]);
        Assert.Equal((3u, 2f, 4f, false, true, 1), (area.Layers, area.EnterCost, area.TravelCost, area.ConnectsEdges, area.Enabled, area.Mesh.Value!.PolygonCount));
        var link = world.Read<PathLink2D>(ids["Ferry"]);
        Assert.Equal((new Vector2(1, 2), new Vector2(3, 4), false), (link.Start, link.End, link.Bidirectional));
        var grid = world.Read<WalkableGrid2D>(ids["Grid"]);
        Assert.Equal((new Rect2I(0, 0, 9, 8), new Vector2(16), GridHeuristic.Manhattan), (grid.Cells.Value!.Region, grid.CellSize, grid.Heuristic));
        var pond = world.Read<AvoidanceObstacle2D>(ids["Pond"]);
        Assert.Equal((7f, 3), (pond.Radius, pond.Outline.Value!.GetOutline(0).Length));
        var agent = world.Read<PathAgent2D>(ids["Chaser"]);
        Assert.Equal((5f, false, 12f, 90f, true), (agent.PathDesiredDistance, agent.Active, world.Read<AvoidanceAgent2D>(ids["Chaser"]).Radius,
            world.Read<AvoidanceAgent2D>(ids["Chaser"]).MaxSpeed, world.Has<AvoidanceVelocity2D>(ids["Chaser"])));
        root.Free();
    }
}
