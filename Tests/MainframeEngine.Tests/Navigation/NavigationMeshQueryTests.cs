using System.Numerics;
using MainframeEngine.Ecs;
using static MainframeEngine.Tests.Navigation.NavigationPolygonBuilderTests;

namespace MainframeEngine.Tests.Navigation;

/// <summary>G3.9: the meshes of entities on the map — areas, shared and near edges, links, costs, layers, the funnel.</summary>
public sealed class NavigationMeshQueryTests
{
    internal static NavigationPolygon Mesh(params Vector2[][] outlines)
    {
        var polygon = new NavigationPolygon();
        foreach (var outline in outlines)
            polygon.AddOutline(outline);
        polygon.MakePolygonsFromOutlines();
        return polygon;
    }

    private static NavigationPath2D Query(NavigationHarness h, Vector2 start, Vector2 target,
        NavigationPathPostprocessing post = NavigationPathPostprocessing.CorridorFunnel, uint layers = 1, bool partial = true)
    {
        var path = new NavigationPath2D();
        h.Map.QueryPath(new NavigationPathQuery2D(start, target, layers, post, partial), path);
        return path;
    }

    private static void AssertPoints(NavigationPath2D path, params Vector2[] expected)
    {
        Assert.Equal(expected.Length, path.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.True(Vector2.Distance(expected[i], path.Points[i]) < 0.01f, $"point {i}: {path.Points[i]}, expected {expected[i]}");
    }

    // A 300 × 200 room with a wall hanging from the top (x 100–200, y 0–150): the way round is below it.
    private static NavigationPolygon Room() => Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150));

    [Fact]
    public void AreasJoinTheMapAtTheNextSync()
    {
        using var h = new NavigationHarness(physics: false);
        var area = h.Area(Mesh(Box(0, 0, 100, 100)));
        Assert.Equal(0, h.Map.PolygonCount); // built at the sync
        var iteration = h.Map.IterationId;
        h.Run(1);
        Assert.Equal(1, h.Map.PolygonCount);
        Assert.True(h.Map.IterationId > iteration);

        iteration = h.Map.IterationId;
        h.Run(2);
        Assert.Equal(iteration, h.Map.IterationId);
        h.World.Despawn(area);
        h.Run(1);
        Assert.Equal(0, h.Map.PolygonCount);
    }

    [Fact]
    public void AnOpenRoomIsAStraightLine()
    {
        using var h = new NavigationHarness(physics: false);
        var area = h.Area(Mesh(Box(0, 0, 300, 200)));
        h.Run(1);
        var path = Query(h, new Vector2(10, 10), new Vector2(290, 190));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, new(10, 10), new(290, 190));
        Assert.All(path.OwnerEntities.ToArray(), o => Assert.Equal(area, o));
    }

    [Fact]
    public void TheFunnelTurnsAtTheWallsCorners()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Room());
        h.Run(1);
        var path = Query(h, new Vector2(50, 50), new Vector2(250, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, new(50, 50), new(100, 150), new(200, 150), new(250, 50));

        var back = Query(h, new Vector2(250, 50), new Vector2(50, 50));
        AssertPoints(back, new(250, 50), new(200, 150), new(100, 150), new(50, 50));
    }

    [Fact]
    public void EdgeCenteredAndNoneStayOnTheMesh()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Room());
        h.Run(1);
        foreach (var post in new[] { NavigationPathPostprocessing.EdgeCentered, NavigationPathPostprocessing.None })
        {
            var path = Query(h, new Vector2(50, 50), new Vector2(250, 50), post);
            Assert.Equal(GridPathStatus.Found, path.Status);
            Assert.Equal(new Vector2(50, 50), path.Points[0]);
            Assert.Equal(new Vector2(250, 50), path.Points[^1]);
            Assert.True(path.Count >= 3);
            foreach (var p in path.Points)
                Assert.Equal(p, h.Map.GetClosestPoint(p)); // every point walkable
            Assert.Contains(path.Points.ToArray(), p => p.Y >= 150f); // went under the wall
        }
    }

    [Fact]
    public void AreasSharingAnEdgeConnect()
    {
        using var h = new NavigationHarness(physics: false);
        var left = h.Area(Mesh(Box(0, 0, 100, 100)));
        var right = h.Area(Mesh(Box(0, 0, 100, 100)), new Vector2(100, 0));
        h.Run(1);
        var path = Query(h, new Vector2(10, 50), new Vector2(190, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, new(10, 50), new(190, 50));
        Assert.Equal(left, path.OwnerEntities[0]);
        Assert.Equal(right, path.OwnerEntities[^1]);
        Assert.Empty(h.Map.Mesh.EdgeConnections); // exact shared edge, no margin connection needed
    }

    [Fact]
    public void NearEdgesConnectWithinTheMargin()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Mesh(Box(0, 0, 100, 100)));
        var right = h.Area(Mesh(Box(0, 0, 100, 100)), new Vector2(100.75f, 20f));
        h.Run(1);
        Assert.Single(h.Map.Mesh.EdgeConnections);
        var path = Query(h, new Vector2(10, 50), new Vector2(190, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);

        h.World.Get<LocalTransform2D>(right).Translation = new Vector2(105f, 20f); // beyond the 1 px margin
        h.Run(1);
        Assert.Empty(h.Map.Mesh.EdgeConnections);
        path = Query(h, new Vector2(10, 50), new Vector2(190, 50));
        Assert.Equal(GridPathStatus.Partial, path.Status);
        Assert.True(path.Points[^1].X <= 100f);

        h.Map.EdgeConnectionMargin = 6f;
        h.Run(1);
        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);

        h.World.Get<WalkableArea2D>(right).ConnectsEdges = false;
        h.Run(1);
        Assert.Equal(GridPathStatus.Partial, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);
    }

    [Fact]
    public void LinksJoinIslandsOneWayOrBoth()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Mesh(Box(0, 0, 100, 100), Box(200, 0, 300, 100)));
        var link = h.World.Spawn(new LocalTransform2D(new Vector2(90, 50)), new PathLink2D(Vector2.Zero, new Vector2(120, 0)));
        h.Run(1);
        Assert.True(h.Map.IsLinkConnected(link));
        var path = Query(h, new Vector2(10, 50), new Vector2(290, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, new(10, 50), new(90, 50), new(210, 50), new(290, 50));
        Assert.Equal(link, path.OwnerEntities[1]);
        Assert.Equal(link, path.OwnerEntities[2]);

        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(290, 50), new Vector2(10, 50)).Status);
        h.World.Get<PathLink2D>(link).Bidirectional = false;
        h.Run(1);
        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(10, 50), new Vector2(290, 50)).Status);
        Assert.Equal(GridPathStatus.Partial, Query(h, new Vector2(290, 50), new Vector2(10, 50)).Status);

        h.World.Get<PathLink2D>(link).Enabled = false;
        h.Run(1);
        Assert.False(h.Map.IsLinkConnected(link));
        Assert.Equal(GridPathStatus.Partial, Query(h, new Vector2(10, 50), new Vector2(290, 50)).Status);

        h.World.Get<PathLink2D>(link).Enabled = true;
        h.World.Get<PathLink2D>(link).End = new Vector2(70, 0); // 40 px short of the island: beyond the 4 px radius
        h.Run(1);
        Assert.False(h.Map.IsLinkConnected(link));
    }

    [Fact]
    public void TheFunnelRunsOnBothSidesOfALink()
    {
        using var h = new NavigationHarness(physics: false);
        // Two rooms with walls, joined by a link from the first room's right edge to the second's left edge.
        h.Area(Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)));
        h.Area(Mesh(Box(0, 0, 300, 200), Box(100, 0, 200, 150)), new Vector2(400, 0));
        h.World.Spawn(LocalTransform2D.Identity, new PathLink2D(new Vector2(298, 50), new Vector2(402, 50)));
        h.Run(1);
        var path = Query(h, new Vector2(50, 50), new Vector2(650, 50));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, new(50, 50), new(100, 150), new(200, 150), new(298, 50), new(402, 50), new(500, 150), new(600, 150), new(650, 50));
    }

    [Fact]
    public void TravelAndEnterCostsChooseTheRoute()
    {
        using var h = new NavigationHarness(physics: false);
        // Start and goal rooms joined by a short middle corridor (y 0–100) and a long detour (y 200–300 via side columns).
        h.Area(Mesh(Box(0, 0, 100, 300)));
        h.Area(Mesh(Box(300, 0, 400, 300)));
        var middle = h.Area(Mesh(Box(100, 0, 300, 100)));
        h.Area(Mesh(Box(100, 200, 300, 300)));
        h.Run(1);
        var path = Query(h, new Vector2(50, 50), new Vector2(350, 50));
        Assert.DoesNotContain(path.Points.ToArray(), p => p.Y > 150f);

        h.World.Get<WalkableArea2D>(middle).TravelCost = 10f;
        h.Run(1);
        path = Query(h, new Vector2(50, 50), new Vector2(350, 50));
        Assert.Contains(path.Points.ToArray(), p => p.Y >= 200f);

        h.World.Get<WalkableArea2D>(middle).TravelCost = 1f;
        h.World.Get<WalkableArea2D>(middle).EnterCost = 1000f;
        h.Run(1);
        path = Query(h, new Vector2(50, 50), new Vector2(350, 50));
        Assert.Contains(path.Points.ToArray(), p => p.Y >= 200f);
    }

    [Fact]
    public void LayersFilterAreas()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Mesh(Box(0, 0, 100, 100)));
        var b = h.Area(Mesh(Box(0, 0, 100, 100)), new Vector2(100, 0));
        h.World.Get<WalkableArea2D>(b).Layers = 2;
        h.Run(1);
        Assert.Equal(GridPathStatus.Partial, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);
        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(10, 50), new Vector2(190, 50), layers: 3).Status);
        Assert.Equal(GridPathStatus.InvalidPoint, Query(h, new Vector2(10, 50), new Vector2(190, 50), layers: 4).Status);
    }

    [Fact]
    public void OffMeshPointsSnapAndUnreachableTargetsArePartial()
    {
        using var h = new NavigationHarness(physics: false);
        h.Area(Mesh(Box(0, 0, 100, 100), Box(200, 0, 300, 100)));
        h.Run(1);
        var path = Query(h, new Vector2(-50, 50), new Vector2(50, 150));
        Assert.Equal(GridPathStatus.Partial, path.Status); // the target is off the mesh
        AssertPoints(path, new(0, 50), new(50, 100));

        path = Query(h, new Vector2(10, 50), new Vector2(250, 50));
        Assert.Equal(GridPathStatus.Partial, path.Status); // another island
        Assert.Equal(new Vector2(100, 50), path.Points[^1]);
        Assert.Equal(GridPathStatus.NotFound, Query(h, new Vector2(10, 50), new Vector2(250, 50), partial: false).Status);
        Assert.Equal(GridPathStatus.NotFound, Query(h, new Vector2(10, 50), new Vector2(50, 150), partial: false).Status);

        Assert.Equal(new Vector2(50, 50), h.Map.GetClosestPoint(new Vector2(50, 50)));
        Assert.Equal(new Vector2(100, 40), h.Map.GetClosestPoint(new Vector2(140, 40)));
    }

    [Fact]
    public void RotatedAndScaledAreasPlaceTheirPolygons()
    {
        using var h = new NavigationHarness(physics: false);
        var area = h.Area(Room());
        h.World.Get<LocalTransform2D>(area) = new LocalTransform2D(new Vector2(500, 100), MathF.PI / 2f, new Vector2(2f)); // local +x → global +y
        h.Run(1);
        static Vector2 G(Vector2 local) => new(500 - local.Y * 2f, 100 + local.X * 2f);
        var path = Query(h, G(new Vector2(50, 50)), G(new Vector2(250, 50)));
        Assert.Equal(GridPathStatus.Found, path.Status);
        AssertPoints(path, G(new(50, 50)), G(new(100, 150)), G(new(200, 150)), G(new(250, 50)));
    }

    [Fact]
    public void ChangesRebuildTheMeshAtTheNextSync()
    {
        using var h = new NavigationHarness(physics: false);
        var mesh = Mesh(Box(0, 0, 100, 100));
        var area = h.Area(mesh);
        h.Run(1);
        var iteration = h.Map.IterationId;
        mesh.SetMesh([new(0, 0), new(200, 0), new(200, 100), new(0, 100)], [[0, 1, 2, 3]]);
        Assert.Equal(iteration, h.Map.IterationId);
        h.Run(1);
        Assert.True(h.Map.IterationId > iteration);
        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);

        h.World.Get<WalkableArea2D>(area).Enabled = false;
        h.Run(1);
        Assert.Equal(0, h.Map.PolygonCount);
        Assert.Equal(GridPathStatus.InvalidPoint, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);
    }

    [Fact]
    public void GridsWinWhereTheyContainTheStart()
    {
        using var h = new NavigationHarness(physics: false);
        var area = h.Area(Mesh(Box(0, 0, 400, 400)));
        var grid = h.Cells(4, 4, 32f, out _);
        h.Run(1);
        var onGrid = Query(h, new Vector2(16, 16), new Vector2(100, 16));
        Assert.Equal(grid, onGrid.OwnerEntities[0]);
        Assert.NotEqual(0, onGrid.Cells.Length);
        var onMesh = Query(h, new Vector2(300, 300), new Vector2(350, 350));
        Assert.Equal(area, onMesh.OwnerEntities[0]);
    }

    [Fact]
    public void BadPolygonsAreSkippedAndWindingIsFixed()
    {
        using var h = new NavigationHarness(physics: false);
        var polygon = new NavigationPolygon();
        polygon.SetMesh([new(0, 0), new(100, 0), new(100, 100), new(0, 100), new(200, 0), new(200, 100)],
            [[3, 2, 1, 0], [1, 4, 5, 2], [0, 1, 99], [0, 1]]);
        h.Area(polygon);
        h.Run(1);
        Assert.Equal(2, h.Map.PolygonCount);
        Assert.Equal(GridPathStatus.Found, Query(h, new Vector2(10, 50), new Vector2(190, 50)).Status);
    }

    [Fact]
    public void QueriesAreDeterministicAndAllocationFree()
    {
        using var h = new NavigationHarness(physics: false);
        var holes = new List<Vector2[]> { Box(0, 0, 1000, 1000) };
        for (var y = 0; y < 6; y++)
            for (var x = 0; x < 6; x++)
                holes.Add(Box(60 + x * 150 + y * 7, 60 + y * 150, 120 + x * 150, 140 + y * 150 - x * 5));
        h.Area(Mesh([.. holes]));
        h.Run(1);
        var a = Query(h, new Vector2(20, 20), new Vector2(980, 970));
        var b = Query(h, new Vector2(20, 20), new Vector2(980, 970));
        Assert.Equal(GridPathStatus.Found, a.Status);
        Assert.Equal(a.Points.ToArray(), b.Points.ToArray());

        var path = new NavigationPath2D();
        var query = new NavigationPathQuery2D(new Vector2(20, 980), new Vector2(970, 30));
        for (var i = 0; i < 4; i++)
            h.Map.QueryPath(query, path);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                h.Map.QueryPath(query, path);
        }));
        Assert.Equal(GridPathStatus.Found, path.Status);
    }
}
