using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Navigation;

/// <summary>Baking the ground of entities (docs/navigation/navigation.md#baking-from-entities): each scene of nodes is baked, converted, and baked again as entities.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class GroundBakerTests
{
    private static readonly Vector2[] s_kite = [new(-30, -30), new(30, -20), new(0, 40)];

    private static CollisionShape2D Collision(Shape2D shape, Vector2 at = default) => new() { Name = "Shape", Shape = shape, Position = at };

    private static StaticBody2D Wall(string name, Shape2D shape, Vector2 at, float rotation = 0f, uint layer = 1)
    {
        var body = new StaticBody2D { Name = name, Position = at, Rotation = rotation, CollisionLayer = layer };
        body.AddChild(Collision(shape, new Vector2(3, -2)));
        return body;
    }

    private static void AddWalls(Node to)
    {
        to.AddChild(Wall("Box", new RectangleShape2D { Size = new Vector2(100, 60) }, new Vector2(120, 100), 0.4f));
        to.AddChild(Wall("Disc", new CircleShape2D { Radius = 30 }, new Vector2(300, 90)));
        to.AddChild(Wall("Pill", new CapsuleShape2D { Radius = 20, Height = 90 }, new Vector2(420, 200), 1f));
        to.AddChild(Wall("Kite", new ConvexPolygonShape2D { Points = s_kite }, new Vector2(200, 230)));
        to.AddChild(Wall("Ghost", new RectangleShape2D { Size = new Vector2(80, 80) }, new Vector2(320, 230), layer: 4));
        var crate = new RigidBody2D { Name = "Crate", Position = new Vector2(320, 230) };
        crate.AddChild(Collision(new RectangleShape2D { Size = new Vector2(40, 40) }));
        to.AddChild(crate);
    }

    private static World Convert(Node root, out SceneEntities ids)
    {
        var scene = NodeTwins.Convert(root, out var problems);
        Assert.Empty(problems);
        var world = new World();
        ids = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        return world;
    }

    [Fact]
    public void AnAreaIsCutLikeTheNodes()
    {
        using var h = new NavigationHarness();
        var region = h.Add(new NavigationRegion2D
        {
            Name = "Region",
            Position = new Vector2(40, 10),
            Rotation = 0.1f,
            NavigationPolygon = new NavigationPolygon { BakingRect = new Rect2(0, 0, 500, 320), AgentRadius = 6f, ParsedCollisionMask = 1 },
        });
        AddWalls(region);
        region.AddChild(new Polygon2D { Name = "Pool", Position = new Vector2(60, 250), Polygon = s_kite });
        region.AddChild(new NavigationObstacle2D { Name = "Pond", Position = new Vector2(440, 60), Vertices = s_kite, AffectNavigationMesh = true });
        h.Run(1);
        using var world = Convert(h.Scene, out var ids);
        Assert.True(region.Bake());

        Assert.True(GroundBaker.Bake(world, ids["Region"], out var error), error);
        var (mine, theirs) = (world.Read<WalkableArea2D>(ids["Region"]).Mesh.Value!, region.NavigationPolygon!);
        Assert.Equal(theirs.PolygonCount, mine.PolygonCount);
        Assert.Equal(theirs.Vertices.Length, mine.Vertices.Length);
        for (var i = 0; i < mine.Vertices.Length; i++)
            Assert.True(Vector2.Distance(mine.Vertices[i], theirs.Vertices[i]) < 0.05f, $"{mine.Vertices[i]} {theirs.Vertices[i]}");

        // From a query, wherever it is; and what is not asked for is left out.
        Assert.True(GroundBaker.Bake(world, ids["Region"], out _, world.Query<Collider2D, Body2D>()));
        Assert.NotEqual(theirs.Vertices.Length, mine.Vertices.Length); // no pool and no pond
        mine.SourceGeometryMode = NavigationSourceGeometryMode.GroupsExplicit;
        Assert.False(GroundBaker.Bake(world, ids["Region"], out error));
        Assert.Contains("query", error);
        Assert.False(GroundBaker.Bake(world, ids["Box"], out error));
        Assert.Contains("WalkableArea2D", error);
    }

    [Fact]
    public void AGridHasTheWallsThatThePhysicsBakeFinds()
    {
        using var h = new NavigationHarness();
        AddWalls(h.Scene);
        h.Add(Wall("Rail", new SegmentShape2D { A = new Vector2(-60, 0), B = new Vector2(60, 40) }, new Vector2(100, 280)));
        h.Add(Wall("Fence", new ConcavePolygonShape2D { Segments = [new(0, 0), new(90, 0), new(90, 0), new(90, 90)] }, new Vector2(300, 250)));
        var grid = h.Add(new NavigationGrid2D { Name = "Grid", Position = new Vector2(7, -5), Region = new Rect2I(1, 0, 48, 40), CellSize = new Vector2(10), AgentRadius = 4f });
        h.Run(1);
        using var world = Convert(h.Scene, out var ids);
        grid.Bake();
        Assert.True(GroundBaker.Bake(world, ids["Grid"], out var error), error);
        var cells = world.Read<WalkableGrid2D>(ids["Grid"]).Cells.Value!;
        var different = 0;
        for (var y = 0; y < 40; y++)
        {
            for (var x = 1; x < 49; x++)
                different += cells.IsCellSolid(new Vector2I(x, y)) != grid.Data!.IsCellSolid(new Vector2I(x, y)) ? 1 : 0;
        }

        Assert.InRange(cells.SolidCount, 200, 1000);
        Assert.InRange(different, 0, 6); // round shapes have 24 corners here
        Assert.Equal(NavigationGridSource.Physics, cells.BakedFrom);
        world.Get<GridBake>(ids["Grid"]).Mask = 4;
        Assert.True(GroundBaker.Bake(world, ids["Grid"], out _));
        Assert.True(cells.IsCellSolid(new Vector2I(31, 23)));
        Assert.False(cells.IsCellSolid(new Vector2I(11, 10)));
    }

    private static Entity Solid(World world, Shape2D shape, Vector2 at, Entity parent = default, uint layer = 1)
    {
        var body = world.Spawn(new LocalTransform2D(at), new Body2D(BodyMode.Static) { Layer = layer }, new Collider2D(shape));
        if (!parent.IsNull)
            world.Add(body, new Parent(parent));
        return body;
    }

    private static RectangleShape2D Rectangle(float width, float height) => new() { Size = new Vector2(width, height) };

    private static float SizeOf(NavigationPolygon mesh) => mesh.Polygons.Sum(p => NavigationPolygonBuilderTests.Area(mesh.Vertices, p));

    private static Entity Room(World world, out NavigationPolygon mesh, float width, float height, float radius = 0f)
    {
        mesh = new NavigationPolygon { BakingRect = new Rect2(0, 0, width, height), AgentRadius = radius };
        return world.Spawn(LocalTransform2D.Identity, new WalkableArea2D(ResourceHandle.Of(mesh)));
    }

    private static void Bake(World world, Entity ground) => Assert.True(GroundBaker.Bake(world, ground, out var error), error);

    [Fact]
    public void WallsAreCutOutWithRoomForTheAgent()
    {
        using var h = new NavigationHarness();
        var room = Room(h.World, out var mesh, 400, 300, radius: 10f);
        Solid(h.World, Rectangle(100, 60), new Vector2(200, 150), room);
        Bake(h.World, room);
        Assert.Equal(380f * 280f - 120f * 80f, SizeOf(mesh));
        h.Run(1);
        bool Walkable(Vector2 point) => Vector2.Distance(h.Map.GetClosestPoint(point), point) < 0.01f;
        Assert.False(Walkable(new Vector2(145, 150)));
        Assert.True(Walkable(new Vector2(135, 150)));
        Assert.False(Walkable(new Vector2(5, 150)));
        var path = new NavigationPath2D();
        h.Map.QueryPath(new NavigationPathQuery2D(new Vector2(50, 150), new Vector2(350, 150)), path);
        Assert.Equal((GridPathStatus.Found, 4), (path.Status, path.Count)); // round two of its corners

        // What is attached is cut where it is on the area, wherever that is.
        h.World.Get<LocalTransform2D>(room) = new LocalTransform2D(new Vector2(1000, 500), MathF.PI / 2f, Vector2.One);
        Bake(h.World, room);
        Assert.Equal(380f * 280f - 120f * 80f, SizeOf(mesh), 0);
        h.Run(1);
        Assert.False(Walkable(new Vector2(850, 700))); // (200, 150) there
        Assert.True(Walkable(new Vector2(850, 560)));
    }

    [Fact]
    public void EveryKindOfWallIsCutOutAndTheMeshSaysWhatCounts()
    {
        using var world = new World();
        var room = Room(world, out var mesh, 600, 200);
        const float all = 600f * 200f;
        float Cut(Entity wall)
        {
            Bake(world, room);
            var cut = all - SizeOf(mesh);
            world.Despawn(wall);
            return cut;
        }

        var middle = new Vector2(300, 100);
        Assert.InRange(Cut(Solid(world, new CircleShape2D { Radius = 30 }, middle, room)), MathF.PI * 900 * 0.95f, MathF.PI * 900);
        Assert.InRange(Cut(Solid(world, new CapsuleShape2D { Radius = 20, Height = 80 }, middle, room)), 1600 + MathF.PI * 400 * 0.95f, 1600 + MathF.PI * 400);
        Assert.Equal(1800f, Cut(Solid(world, new ConvexPolygonShape2D { Points = [new(-30, -30), new(30, -30), new(0, 30)] }, middle, room)), 1);
        Vector2[] square = [new(-20, -20), new(20, -20), new(20, -20), new(20, 20), new(20, 20), new(-20, 20), new(-20, 20), new(-20, -20)];
        Assert.Equal(1600f, Cut(Solid(world, new ConcavePolygonShape2D { Segments = square }, middle, room)), 1);

        var tiles = new TileMap { TileSet = TileMapNavigationTests.MakeTileSet() };
        for (var y = 2; y < 8; y++)
            tiles.SetCell(new Vector2I(5, y), 0, TileMapNavigationTests.Wall);
        tiles.SetCell(new Vector2I(10, 2), 0, TileMapNavigationTests.Floor);
        Assert.Equal(16f * 96f, Cut(world.Spawn(LocalTransform2D.Identity, new Parent(room), new TileLayer(ResourceHandle.Of(tiles)))), 1);
        var pond = ResourceHandle.Of(new NavigationPolygon { Outlines = [[new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)]] });
        Assert.Equal(400f, Cut(world.Spawn(new LocalTransform2D(middle), new Parent(room), new AvoidanceObstacle2D { Outline = pond, CutsGround = true })), 1);
        Assert.Equal(0f, Cut(world.Spawn(new LocalTransform2D(middle), new Parent(room), new AvoidanceObstacle2D { Outline = pond })), 1);

        // Not on the layers, not a drawing, not one that moves.
        mesh.ParsedCollisionMask = 1;
        Assert.Equal(0f, Cut(Solid(world, Rectangle(20, 20), middle, room, layer: 2)), 1);
        Entity Drawn() => world.Spawn(new LocalTransform2D(middle), new Parent(room), new Drawing(ResourceHandle.Of<CanvasDrawing>(new PolygonDrawing { Polygon = [new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)] })));
        Assert.Equal(400f, Cut(Drawn()), 1);
        mesh.ParsedGeometryType = NavigationParsedGeometryType.StaticColliders;
        Assert.Equal(0f, Cut(Drawn()), 1);
        var crate = Solid(world, Rectangle(20, 20), middle, room);
        world.Get<Body2D>(crate).Mode = BodyMode.Dynamic;
        Assert.Equal(0f, Cut(crate), 1);

        mesh.BakingRect = default;
        Assert.False(GroundBaker.Bake(world, room, out var error));
        Assert.Contains("no outlines", error);
    }

    [Fact]
    public void AGridHasTheCellsThatWallsOverlap()
    {
        using var world = new World();
        var data = new NavigationGridData { Region = new Rect2I(0, 0, 8, 6) };
        var grid = world.Spawn(LocalTransform2D.Identity, new WalkableGrid2D(ResourceHandle.Of(data), new Vector2(10)), new GridBake());
        string Cells()
        {
            Bake(world, grid);
            return string.Join('\n', Enumerable.Range(0, 6).Select(y => string.Concat(Enumerable.Range(0, 8).Select(x => data.IsCellSolid(new Vector2I(x, y)) ? '#' : '.'))));
        }

        var wall = Solid(world, Rectangle(20, 10), new Vector2(30, 15)); // exactly two cells: those it only touches stay open
        Solid(world, new CircleShape2D { Radius = 4 }, new Vector2(65, 45));
        Solid(world, new CapsuleShape2D { Radius = 3, Height = 16 }, new Vector2(15, 40));
        Solid(world, new ConvexPolygonShape2D { Points = [new(-3, -3), new(3, -3), new(0, 3)] }, new Vector2(55, 5));
        Solid(world, Rectangle(10, 10), new Vector2(5, 25), layer: 4);
        world.Get<Body2D>(Solid(world, Rectangle(10, 10), new Vector2(75, 25))).Mode = BodyMode.Kinematic;
        Assert.Equal("""
            .....#..
            ..##....
            ........
            .#......
            .#....#.
            ........
            """.ReplaceLineEndings("\n"), Cells());
        world.Get<Body2D>(wall).Layer = 4;
        world.Get<GridBake>(grid) = new GridBake { Mask = 4, AgentRadius = 6f }; // more than half a cell: the ones beside too
        Assert.Equal("""
            .####...
            #####...
            #####...
            ##......
            ........
            ........
            """.ReplaceLineEndings("\n"), Cells());
    }

    [Fact]
    public void ACharacterWalksRoundTheWallsThatWereBaked()
    {
        using var h = new NavigationHarness();
        var grid = h.Cells(20, 12, 20f, out _);
        Solid(h.World, Rectangle(20, 200), new Vector2(200, 100));
        Bake(h.World, grid);
        PathCharacterSystems.AddSystems(h.Tree.Schedules);
        var body = h.World.Spawn(new LocalTransform2D(new Vector2(60, 40)), new Body2D(BodyMode.Kinematic), new Collider2D(new CircleShape2D { Radius = 6 }), default(BodyVelocity2D), new Character2D());
        h.World.Add(body, new PathAgent2D(new Vector2(340, 40)) { PathDesiredDistance = 8f, TargetDesiredDistance = 6f });
        var lowest = 0f;
        for (var i = 0; i < 600 && h.World.Read<PathAgent2D>(body).State != PathAgentState.Arrived; i++)
        {
            h.Run(1);
            lowest = MathF.Max(lowest, h.World.Read<LocalTransform2D>(body).Translation.Y);
        }

        var at = h.World.Read<LocalTransform2D>(body).Translation;
        Assert.True(Vector2.Distance(at, new Vector2(340, 40)) < 6f, $"at {at}");
        Assert.True(lowest > 200f, "round the end of the wall");
    }

    [Fact]
    public void TheWallsOfTilesAndOfNewAttachedEntitiesAreRead()
    {
        using var world = new World();
        var map = TileMapNavigationTests.Map(new Rect2I(0, 0, 10, 4));
        map.SetCell(new Vector2I(3, 2), 0, TileMapNavigationTests.Wall);
        world.Spawn(new LocalTransform2D(new Vector2(160, 0)), new TileLayer(ResourceHandle.Of(map)));
        var cart = world.Spawn(new LocalTransform2D(new Vector2(32, 32)));
        world.Spawn(new LocalTransform2D(new Vector2(16, 0)), new Parent(cart), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = new Vector2(8, 8) }));
        var data = new NavigationGridData { Region = new Rect2I(0, 0, 30, 8) };
        var ground = world.Spawn(new LocalTransform2D(Vector2.Zero), new WalkableGrid2D(ResourceHandle.Of(data), new Vector2(16)));
        Assert.True(GroundBaker.Bake(world, ground, out var error), error);
        Assert.True(data.IsCellSolid(new Vector2I(13, 2)));
        Assert.True(data.IsCellSolid(new Vector2I(2, 1)) && data.IsCellSolid(new Vector2I(3, 2))); // round (48, 32)
        Assert.Equal(5, data.SolidCount);
    }

    [Fact]
    public void AGridFollowsTheTilesOfItsEntity()
    {
        using var h = new NavigationHarness(physics: false);
        var map = TileMapNavigationTests.Map(new Rect2I(0, 0, 10, 5));
        var world = h.Tree.World;
        var layer = world.Spawn(new LocalTransform2D(new Vector2(100, 50)), new TileLayer(ResourceHandle.Of(map)), new WalkableTiles2D { WeightData = StringName.Of("weight") });
        NavigationPath2D Path()
        {
            var path = new NavigationPath2D();
            h.Map.QueryPath(new NavigationPathQuery2D(new Vector2(108, 58), new Vector2(252, 58), Postprocessing: NavigationPathPostprocessing.None), path);
            return path;
        }

        h.Run(1);
        var straight = Path();
        Assert.Equal((GridPathStatus.Found, 10, layer), (straight.Status, straight.Cells.Length, straight.OwnerEntities[0]));
        for (var y = 0; y < 5; y++)
            map.SetCell(new Vector2I(4, y), 0, y == 4 ? TileMapNavigationTests.Mud : TileMapNavigationTests.Wall);
        h.Run(1);
        Assert.Contains(new Vector2I(4, 4), Path().Cells.ToArray());
        world.Get<WalkableTiles2D>(layer).PhysicsLayer = 1;
        h.Run(1);
        Assert.Equal(10, Path().Cells.Length);

        var painted = false;
        void Paint()
        {
            for (var i = 0; i < 30; i++)
            {
                map.SetCell(new Vector2I(2, 2), 0, (painted = !painted) ? TileMapNavigationTests.Wall : TileMapNavigationTests.Mud);
                h.Run(1);
            }
        }

        Paint();
        Assert.Equal(0, AllocationGate.SmallestWindow(Paint));
        world.Despawn(layer);
        h.Run(1);
        Assert.Equal(GridPathStatus.InvalidPoint, Path().Status);
    }

    [Fact]
    public void AGridOfNodesThatReadsTilesGoesToTheirEntity()
    {
        var root = new Node2D { Name = "Level" };
        root.AddChild(new NavigationGrid2D { Name = "Grid", Source = NavigationGridSource.TileMapLayer, TileMapLayerPath = "../Tiles", TilePhysicsLayer = 1, WeightDataLayer = "weight", NavigationLayers = 2 });
        root.AddChild(new TileMapLayer { Name = "Tiles", TileSet = TileMapNavigationTests.MakeTileSet() });
        using (var world = new World())
        {
            var ids = NodeTwins.Convert(root, out _)!.Spawn(world);
            var tiles = world.Read<WalkableTiles2D>(ids["Tiles"]);
            Assert.Equal((1, "solid", "weight", 2u), (tiles.PhysicsLayer, tiles.SolidData.Value, tiles.WeightData.Value, tiles.Layers));
        }

        root.GetNode<NavigationGrid2D>("Grid").TileMapLayerPath = "../Nowhere";
        Assert.Null(NodeTwins.Convert(root, out var problems));
        Assert.Contains("Nowhere", Assert.Single(problems));
        root.Free();
    }
}
