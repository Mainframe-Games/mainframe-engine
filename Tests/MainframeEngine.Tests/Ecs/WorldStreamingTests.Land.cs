using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

public sealed partial class WorldStreamingTests
{
    // 8 x 8 tiles of 64 m, with a coarse map and shapes that the tiles add.
    private static TerrainWorld SmallLand() => new()
    {
        SizeMeters = 512,
        TileMeters = 64,
        FarSpacing = 8,
        Recipe = new TerrainRecipe
        {
            Seed = 3,
            Steps =
            [
                new HillShape { WidthMeters = 260f, HeightMeters = 60f, Octaves = 3 },
                new HydraulicErosion { Strength = 0.1f, CellMeters = 4f, Sizes = 1 },
                new RiversAndLakes { SourceArea = 5_000f, Rivers = 20, LakeMeters = 8f },
                new GullyErosion { WidthMeters = 20f, Strength = 0.3f, Octaves = 3 },
            ],
            Surfaces = [new SurfaceRule(), new SurfaceRule { Layer = 1, Slope = new Vector2(15f, 25f) }],
        },
    };

    private static void SaveLand(TerrainWorld land, float far = 0f)
    {
        land.MakeMap(TestContext.Current.CancellationToken);
        ResourceSaver.Save(land, "Assets/Worlds/land.mfres");
        land.SaveMap();
        var cells = new StreamedCells { Land = land };
        ResourceSaver.Save(cells, Cells);
        using var world = new World();
        world.Spawn(new LocalTransform(Vector3.Zero), new StreamingSource { Radius = 60f, Ahead = 20f, Far = far });
        world.Spawn(new StreamedWorld(ResourceHandle.Of(cells)));
        EntityScene.FromWorld(world).Save(Level);
        ResourceLoader.ClearCache();
    }

    [Fact]
    public void TheTilesOfALandAreTheGroundOfTheCells()
    {
        var land = SmallLand();
        SaveLand(land, far: 2000f);
        Start();
        Tick(10);
        var ground = World.Resource<Terrains>();
        Assert.Equal(9, ground.Count);
        var data = ResourceTable<TerrainData>.Count;
        var meshes = ResourceTable<Mesh>.Count;
        for (var x = 0f; x <= 180f; x += 6f)
        {
            MoveTo(x);
            Tick();
            Assert.True(ground.TryGetHeight(x, 0f, out var height), $"no ground at {x}");
            Assert.InRange(height - land.HeightAt(x, 0.0), -4f, 4f);
            Assert.Equal(Vector3.Zero, OffPlace(World)); // what shows a tile is where the tile is
        }

        MoveTo(5000f);
        Tick(10);
        Assert.Equal(0, ground.Count);
        MoveTo(0f);
        Tick(10);
        Assert.Equal(9, ground.Count);
        Assert.Equal(data, ResourceTable<TerrainData>.Count);
        Assert.Equal(meshes, ResourceTable<Mesh>.Count);
    }

    // How far a chunk is from the terrain that it hangs from, less its place on it: they may count from another cell of the world.
    private static Vector3 OffPlace(World world)
    {
        var worst = Vector3.Zero;
        foreach (var chunk in world.Query<Parent, MeshInstance>())
        {
            for (var row = 0; row < chunk.Count; row++)
            {
                var (entity, owner) = (chunk.Entities[row], chunk.ReadColumn<Parent>()[row].Value);
                world.TryGet<WorldCell>(entity, out var cell);
                world.TryGet<WorldCell>(owner, out var of);
                worst = Vector3.Max(worst, Vector3.Abs(cell.RelativeTo(of)));
            }
        }

        return worst;
    }

    [Fact]
    public void TilesMeetBitForBit()
    {
        var land = SmallLand();
        land.MakeMap(TestContext.Current.CancellationToken);
        var tiles = new Dictionary<Vector2I, TerrainData>();
        for (var z = -4; z < 4; z++)
            for (var x = -4; x < 4; x++)
                tiles.Add(new Vector2I(x, z), land.CreateTile(new Vector2I(x, z), TestContext.Current.CancellationToken));
        var wet = 0;
        foreach (var (at, tile) in tiles)
        {
            var side = tile.VerticesPerSide;
            for (var i = 0; i < side; i++)
            {
                if (tiles.TryGetValue(at + new Vector2I(1, 0), out var east))
                    Same(tile, (i * side) + side - 1, east, i * side);
                if (tiles.TryGetValue(at + new Vector2I(0, 1), out var south))
                    Same(tile, ((side - 1) * side) + i, south, i);
            }
        }

        Assert.True(wet > 10, "no lake lies across an edge");

        // Every part of a river goes on where the one before it ends.
        var ends = new List<Vector3>();
        var starts = new List<Vector3>();
        foreach (var (at, tile) in tiles)
        {
            var corner = new Vector3(at.X * 64f, 0f, at.Y * 64f);
            foreach (var part in tile.Rivers)
            {
                starts.Add(part.GetPointPosition(0) + corner);
                ends.Add(part.GetPointPosition(part.PointCount - 1) + corner);
            }
        }

        Assert.True(starts.Count > land.Rivers.Count, "no river crosses an edge");
        Assert.Equal(land.Rivers.Count, starts.Count(start => !ends.Exists(end => Vector3.Distance(start, end) < 1e-3f)));

        void Same(TerrainData a, int i, TerrainData b, int j)
        {
            Assert.Equal(a.Heights[i], b.Heights[j]);
            Assert.Equal(a.BedHeights[i], b.BedHeights[j]);
            wet += a.Heights[i] > a.BedHeights[i] ? 1 : 0;
        }
    }

    [Fact]
    public void AMapFromItsFilesGivesTheSameTiles()
    {
        var land = SmallLand();
        SaveLand(land);
        var loaded = ResourceLoader.Load<TerrainWorld>("Assets/Worlds/land.mfres");
        Assert.True(loaded.HasMap);
        Assert.False(loaded.IsMapOutdated);
        foreach (var at in (Vector2I[])[new(-4, -4), new(0, 0), new(3, 1)])
        {
            var (made, read) = (land.CreateTile(at, TestContext.Current.CancellationToken), loaded.CreateTile(at, TestContext.Current.CancellationToken));
            Assert.Equal(made.GeneratedHash, read.GeneratedHash);
            Assert.Equal(made.GeneratedSurfaceHash, read.GeneratedSurfaceHash);
        }

        loaded.Recipe!.Seed++;
        Assert.True(loaded.IsMapOutdated);
    }

    [Fact]
    public void AStandInFollowsItsTile()
    {
        var land = SmallLand();
        land.MakeMap(TestContext.Current.CancellationToken);
        var tile = land.CreateTile(new Vector2I(1, -2), TestContext.Current.CancellationToken);
        var ground = land.FarMesh(new Vector2I(1, -2), TestContext.Current.CancellationToken).GetSurface(0);
        ground.Validate();
        for (var z = 0; z <= 8; z++)
            for (var x = 0; x <= 8; x++)
                Assert.InRange(ground.Positions[(z * 9) + x].Y - tile.BedHeights[(z * 8 * 65) + (x * 8)], -1.5f, 1.5f); // the smaller gullies are too fine for it
        foreach (var indices in ground.Lods.Select(static lod => lod.Indices).Prepend(ground.Indices))
        {
            for (var i = 0; i < indices.Length; i += 3)
            {
                var (a, b, c) = (ground.Positions[indices[i]], ground.Positions[indices[i + 1]], ground.Positions[indices[i + 2]]);
                var facing = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                Assert.True(facing.Y > 0.3f || Vector3.Dot(facing, (a - new Vector3(32f, 0f, 32f)) with { Y = 0f }) > 20f, $"{a} {b} {c}");
            }
        }
    }

    // The physics shapes of a tile would take several frames if a body were the first to ask for them.
    [Fact]
    public void ATileComesWithItsPhysicsShapes()
    {
        var land = SmallLand();
        land.MakeMap(TestContext.Current.CancellationToken);
        List<Resource> owned = [];
        Terrains.Prepare(land.MakeTile(new Vector2I(0, 0), owned, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        var data = Assert.Single(owned.OfType<TerrainData>());
        for (var chunk = 0; chunk < data.Prepared!.ChunkCount; chunk++)
            Assert.Equal(Vector3.One, data.Prepared.ShapeOf(chunk)!.JoltCache!.Scale);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlantsOfALandGrowOnlyNearTheCamera(bool here)
    {
        var land = SmallLand();
        land.MakeMap(TestContext.Current.CancellationToken);
        land.FoliageTypes = GrassMesh.Meadow(0, System.Drawing.Color.OliveDrab, reach: 24f);
        List<Resource> owned = [];
        Terrains.Prepare(land.MakeTile(new Vector2I(1, 1), owned, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        var data = Assert.Single(owned.OfType<TerrainData>());
        var foliage = data.Prepared!.Foliage;
        Assert.Equal(4, foliage.TypeCount);
        Assert.Equal(0, foliage.TotalInstances);

        var corner = new Vector3(2f, data.BedHeights[0], 2f);
        Settle(corner);
        var near = foliage.TotalInstances;
        Assert.InRange(near, 1000, 64 * 64 * 18 / 2); // a part of the tile
        Assert.True(foliage.GetTileInstanceCount(0, 0, 0) > 0);
        Settle(corner + new Vector3(500f, 0f, 0f));
        Assert.Equal(0, foliage.TotalInstances);
        Settle(corner);
        Assert.Equal(near, foliage.TotalInstances);

        void Settle(Vector3 camera)
        {
            for (int calm = 0, before = -1; calm < 20; calm = foliage.TotalInstances == before ? calm + 1 : 0)
            {
                before = foliage.TotalInstances;
                foliage.Grow(camera, here);
                if (!here)
                    Thread.Sleep(5);
            }
        }
    }

    [Fact]
    public void ALandThatDoesNotFitSaysSo()
    {
        var land = SmallLand();
        land.TileMeters = 100;
        Assert.Contains("tiles", Assert.Throws<InvalidDataException>(land.Validate).Message);
        land.TileMeters = 64;
        land.MapSpacing = 3;
        Assert.Contains("map", Assert.Throws<InvalidDataException>(land.Validate).Message);
        land.MapSpacing = 4;
        land.FarSpacing = 6;
        Assert.Contains("Stand-ins", Assert.Throws<InvalidDataException>(land.Validate).Message);
    }
}
