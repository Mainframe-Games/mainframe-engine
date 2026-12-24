using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>#447: ground in tiles that come and go: paths that cross them, what a change does to walkers, and ground that is not there yet (docs/navigation/navigation.md#ground-in-tiles).</summary>
public sealed partial class NavigationTiles3DTests : IDisposable
{
    [Component]
    internal struct Far;

    private readonly SceneTree _tree;
    private readonly NavigationServer3D _navigation = new();

    public NavigationTiles3DTests()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        servers.Register(_navigation);
        _tree = new SceneTree(servers);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }

    private World World => _tree.World;

    private NavigationMap3D Map => _navigation.GetMap(_tree.Root.World3D);

    private void Run(int frames)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    private static NavigationMesh Settings(float tile = 20f) => new() { AgentRadius = 0.4f, CellSize = 0.2f, CellHeight = 0.1f, TileSize = tile };

    // 100 × 60 m of floor in tiles of 20 m, five by three, with a wall across the border of the middle tile and the next.
    private IReadOnlyList<Entity> Ground(bool wall = true)
    {
        Block(new Vector3(0, -0.5f, 0), new Vector3(100, 1, 60));
        if (wall)
            Block(new Vector3(10, 1, 0), new Vector3(1, 2, 12));
        var tiles = GroundBaker.SpawnTiles(World, Settings(), World.Query<Body3D>(), out var error);
        Assert.True(tiles.Count == 15, error ?? $"{tiles.Count} tiles");
        Run(1);
        return tiles;
    }

    private void Block(Vector3 centre, Vector3 size) =>
        World.Spawn(new LocalTransform(centre), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));

    private Entity TileAt(IReadOnlyList<Entity> tiles, float x, float z) => tiles.Single(it => World.Read<LocalTransform>(it).Translation == new Vector3(x, 0, z));

    private NavigationPath3D Query(Vector3 from, Vector3 to)
    {
        var path = new NavigationPath3D();
        Map.QueryPath(new NavigationPathQuery3D(from, to, AllowPartialPath: true), path);
        return path;
    }

    private static float Length(NavigationPath3D path)
    {
        var sum = 0f;
        for (var i = 1; i < path.Count; i++)
            sum += Vector3.Distance(path.Points[i - 1], path.Points[i]);
        return sum;
    }

    [Fact]
    public void PathsCrossFromTileToTile()
    {
        var tiles = Ground();
        Assert.Single(Map.Surfaces);
        var path = Query(new Vector3(-38, 0, 0), new Vector3(38, 0, 0));
        Assert.Equal(GridPathStatus.Found, path.Status);
        // Round the end of the wall, 6.4 m to the side, and else as straight as in one piece.
        Assert.InRange(Length(path), 76.8f, 78.5f);
        Assert.Contains(path.Points.ToArray(), static p => MathF.Abs(p.X - 10f) < 1.5f && MathF.Abs(p.Z) is > 6.2f and < 7f);
        Assert.Equal(TileAt(tiles, -40, 0), path.OwnerEntities[0]);
        Assert.Equal(TileAt(tiles, 40, 0), path.OwnerEntities[^1]);
    }

    [Fact]
    public void TilesComeAndGo()
    {
        var tiles = Ground(wall: false);
        var (from, to) = (new Vector3(-38, 0, 0), new Vector3(38, 0, 0));
        var straight = Query(from, to);
        var (iteration, aside) = (Map.IterationId, Query(new Vector3(-38, 0, 25), new Vector3(38, 0, 25)));
        Assert.Equal(76f, Length(straight), 0.1f);
        Assert.False(Map.HasChangedFor(straight, iteration));

        var middle = TileAt(tiles, 0, 0);
        var mesh = World.Read<WalkableArea3D>(middle).Mesh;
        var place = World.Read<LocalTransform>(middle);
        World.Despawn(middle);
        Run(1);
        Assert.True(Map.HasChangedFor(straight, iteration)); // it went through the tile
        Assert.False(Map.HasChangedFor(aside, iteration)); // and this one passes 15 m from its edge
        var round = Query(from, to);
        Assert.Equal(GridPathStatus.Found, round.Status);
        Assert.True(Length(round) > 78f);

        World.Spawn(place, new WalkableArea3D(mesh));
        Run(1);
        Assert.Equal(76f, Length(Query(from, to)), 0.1f);
        foreach (var tile in Entities())
            World.Despawn(tile);
        Run(1);
        Assert.Empty(Map.Surfaces);
        Assert.Equal(GridPathStatus.InvalidPoint, Query(from, to).Status);

        List<Entity> Entities()
        {
            var all = new List<Entity>();
            foreach (var chunk in World.Query<WalkableArea3D>())
                all.AddRange(chunk.Entities.ToArray());
            return all;
        }
    }

    [Fact]
    public void AWalkerGoesAsFarAsThereIsGroundAndOnWhenMoreComes()
    {
        var tiles = Ground(wall: false);
        var kept = new List<(LocalTransform Place, WalkableArea3D Area)>();
        foreach (var tile in tiles)
        {
            if (World.Read<LocalTransform>(tile).Translation.X < 10f)
                continue;
            kept.Add((World.Read<LocalTransform>(tile), World.Read<WalkableArea3D>(tile)));
            World.Despawn(tile);
        }

        var target = new Vector3(45, 0, 20);
        var walker = World.Spawn(new LocalTransform(new Vector3(-38, 0, 0)), new PathAgent3D(target));
        Run(1);
        var path = _navigation.PathOf(World.Read<PathAgent3D>(walker))!;
        Assert.Equal(GridPathStatus.Partial, path.Status);
        Assert.InRange(path.Points[^1].X, 5f, 10.1f); // the last ground on the way there
        Assert.InRange(path.Points[^1].Z, 8f, 14f);

        void Walk()
        {
            for (var i = 0; i < 600; i++)
            {
                ref var place = ref World.Get<LocalTransform>(walker);
                var by = World.Read<PathAgent3D>(walker).Next - place.Translation;
                if (by.Length() > 0.01f)
                    place.Translation += by / MathF.Max(by.Length(), 1f) * 0.25f;
                Run(1);
            }
        }

        Walk();
        Assert.NotEqual(PathAgentState.Arrived, World.Read<PathAgent3D>(walker).State);
        foreach (var (place, area) in kept)
            World.Spawn(place, area);
        Walk();
        Assert.Equal(PathAgentState.Arrived, World.Read<PathAgent3D>(walker).State);
        Assert.True(Vector3.Distance(World.Read<LocalTransform>(walker).Translation, target) < 1.1f);
    }

    [Fact]
    public void TilesFollowTheOriginOfTheWorld()
    {
        Ground();
        var path = Query(new Vector3(-38, 0, 0), new Vector3(38, 0, 0)).Points.ToArray();
        var cell = new WorldCell(1, 0, 0);
        foreach (var chunk in World.Query<LocalTransform, WalkableArea3D>())
            Assert.False(chunk.Has<WorldCell>()); // they stand in cell 0
        _tree.Root.World3D.OriginCell = cell;
        Run(1);
        var by = default(WorldCell).RelativeTo(cell);
        var moved = Query(new Vector3(-38, 0, 0) + by, new Vector3(38, 0, 0) + by);
        Assert.Equal(path.Length, moved.Count);
        for (var i = 0; i < path.Length; i++)
            Assert.True(Vector3.Distance(path[i] + by, moved.Points[i]) < 2e-3f);
    }

    [Fact]
    public void PathsCrossTilesTwentyKilometresOut()
    {
        Block(new Vector3(0, -0.5f, 0), new Vector3(10, 1, 10)); // the first tile, which the others count from
        Assert.NotEmpty(GroundBaker.SpawnTiles(World, Settings(), World.Query<Body3D>(), out _));
        Run(1);
        var far = World.Spawn(new LocalTransform(new Vector3(20_000, -0.5f, -20_000)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(100, 1, 20) }), new Far());
        var tiles = GroundBaker.SpawnTiles(World, Settings(), World.Query<Far>(), out var error);
        Assert.True(tiles.Count == 5, error ?? $"{tiles.Count} tiles");
        Run(1);
        Assert.Single(Map.Surfaces);
        var path = Query(new Vector3(19_960, 0, -20_005), new Vector3(20_040, 0, -19_995));
        Assert.Equal((GridPathStatus.Found, 2), (path.Status, path.Count));
        Assert.True(World.IsAlive(far));
    }

    [Fact]
    public void ATileOffTheLatticeOrInTheWayIsLeftOut()
    {
        var tiles = Ground(wall: false);
        var mesh = World.Read<WalkableArea3D>(tiles[0]).Mesh;
        World.Spawn(new LocalTransform(new Vector3(105, 0, 0)), new WalkableArea3D(mesh));
        World.Spawn(new LocalTransform(new Vector3(0, 3, 0)), new WalkableArea3D(mesh));
        Run(1);
        Assert.Equal(15, Map.Meshes.Count(static it => it.IsLoaded));
        Assert.Equal(GridPathStatus.Found, Query(new Vector3(-38, 0, 0), new Vector3(38, 0, 0)).Status);
        Assert.Equal(GridPathStatus.InvalidPoint, Query(new Vector3(105, 0, 0), new Vector3(110, 0, 0)).Status);

        Assert.Empty(GroundBaker.SpawnTiles(World, Settings(19.9f), World.Query<Body3D>(), out var error));
        Assert.Contains("whole number", error);
        Assert.Empty(GroundBaker.SpawnTiles(World, Settings(0f), World.Query<Body3D>(), out error));
        Assert.Contains("TileSize", error);
    }

    [Fact]
    public void QueriesOnTilesAllocateNothing()
    {
        Ground();
        var path = new NavigationPath3D();
        void Ask(int i) => Map.QueryPath(new NavigationPathQuery3D(new Vector3(-38, 0, i % 20), new Vector3(38 + i % 3 * 20, 0, 0), AllowPartialPath: true), path);
        for (var i = 0; i < 300; i++)
            Ask(i);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 60; i++)
                Ask(i);
        }));
    }
}
