using System.Numerics;
using MainframeEngine.Ecs;
using static MainframeEngine.Tests.Navigation.NavigationMeshQueryTests;
using static MainframeEngine.Tests.Navigation.NavigationPolygonBuilderTests;

namespace MainframeEngine.Tests.Navigation;

/// <summary>Areas, grids, links and walls of entities on the map (ADR 0366, docs/navigation/navigation.md#ground-of-entities).</summary>
public sealed class WalkableEntityTests
{
    private static readonly Vector2 s_from = new(50, 50);
    private static readonly Vector2 s_to = new(650, 50);

    private static NavigationPath2D Path(NavigationHarness h, Vector2 from, Vector2 to)
    {
        var path = new NavigationPath2D();
        h.Map.QueryPath(new NavigationPathQuery2D(from, to), path);
        return path;
    }

    /// <summary>What agents and obstacles do is drawn, and costs no memory.</summary>
    [Fact]
    public void TheDebugDrawShowsAgentsAndObstacles()
    {
        using var h = new NavigationHarness(physics: false);
        h.Cells(20, 10, 32f, out _);
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        h.Navigation.DebugDrawEnabled = true;
        int Lines()
        {
            h.Run(1);
            h.Tree.Root.DebugLines.Clear();
            h.Run(1);
            return h.Tree.Root.DebugLines.LineCount;
        }

        var bare = Lines();
        h.World.Spawn(new LocalTransform2D(s_from), new PathAgent2D(s_to));
        var path = Lines();
        Assert.True(path > bare + 1, $"{bare} and {path}"); // the way, where it goes next, and the target
        h.World.Spawn(new LocalTransform2D(s_from), new AvoidanceAgent2D(10f, 100f), new AvoidanceVelocity2D { Preferred = new Vector2(10f, 0f) });
        var avoider = Lines();
        Assert.True(avoider > path + 1); // its size and its velocity
        var box = new NavigationPolygon { Outlines = [[new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)]] };
        h.World.Spawn(new LocalTransform2D(new Vector2(320, 120)), new AvoidanceObstacle2D { Outline = ResourceHandle.Of(box) });
        var outline = Lines();
        Assert.Equal(avoider + 4, outline);
        h.World.Spawn(new LocalTransform2D(new Vector2(400, 200)), new AvoidanceObstacle2D(14f));
        Assert.True(Lines() > outline);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                h.Tree.Root.DebugLines.Clear();
                h.Run(1);
            }
        }));
    }

    [Fact]
    public void AnAgentWalksRoundTheWallOverALinkOfEntities()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var hall = h.Area(Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)));
        var island = h.Area(Mesh(Box(0, 0, 200, 200)), new Vector2(500, 0));
        var ferry = world.Spawn(new LocalTransform2D(new Vector2(290, 100)), new PathLink2D(Vector2.Zero, new Vector2(220, 0)));
        var agent = world.Spawn(new LocalTransform2D(s_from), new PathAgent2D(s_to));
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        h.Run(1);
        Assert.True(h.Map.IsLinkConnected(ferry));
        var path = h.Navigation.PathOf(world.Read<PathAgent2D>(agent))!;
        Assert.Equal([s_from, new(100, 150), new(200, 150), new(290, 100), new(510, 100), s_to], path.Points.ToArray());
        Assert.Equal([hall, hall, hall, ferry, ferry, island], path.OwnerEntities.ToArray());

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
    public void AreasJoinAndFollowEveryChange()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var first = h.Area(Mesh(Box(0, 0, 100, 100)));
        var mesh = Mesh(Box(0, 0, 100, 100));
        var area = h.Area(mesh, new Vector2(100, 0));
        h.Run(1);
        var path = Path(h, new Vector2(10, 50), new Vector2(190, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        Assert.Equal(first, path.OwnerEntities[0]);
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
    public void AWallThatIsTurnedAndScaledIsKeptClearOf()
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var outline = new NavigationPolygon { Outlines = [[new(-20, -30), new(20, -30), new(20, 30), new(-20, 30)]] };
        var place = new LocalTransform2D(new Vector2(150, 20), 0.2f, new Vector2(1.5f));
        h.World.Spawn(place, new AvoidanceObstacle2D(0f) { Outline = ResourceHandle.Of(outline) });
        var walker = h.World.Spawn(new LocalTransform2D(new Vector2(0, 5)), new AvoidanceAgent2D(10f, 100f), default(AvoidanceVelocity2D), new Goal { Value = new Vector2(300, 5) });
        var toWall = GlobalTransform2D.From(place).Value.AffineInverse();
        float closest = float.PositiveInfinity, highest = 0f;
        for (var i = 0; i < 300; i++)
        {
            h.Run(1);
            var at = h.World.Read<LocalTransform2D>(walker).Translation;
            var local = toWall.TransformPoint(at);
            closest = MathF.Min(closest, Vector2.Distance(local, Vector2.Clamp(local, new Vector2(-20, -30), new Vector2(20, 30))) * 1.5f);
            highest = MathF.Min(highest, at.Y);
        }

        Assert.True(closest >= 9.5f, $"closest {closest}");
        Assert.True(highest < -20f, $"no higher than {highest}"); // round it
    }

    [Fact]
    public void MovingGroundAllocatesNothing()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var area = h.Area(Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)));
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
}
