using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Tile maps of entities (ADR 0364, docs/2d/tile-maps.md#entities): drawn as the node's, sorted with what stands on them, solid, saved.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class TileLayerTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();
    private readonly CanvasServer _server;
    private readonly TileSet _set;

    public TileLayerTests()
    {
        _server = new CanvasServer(_h.Tree, () => new Vector2(480, 270));
        _h.Tree.Root.SetSize(new Vector2(480, 270));
        // (0,0) is solid, (1,0) a slope, (2,0) a tree top that sorts one cell lower, (3,0) drawn over the rest.
        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(64, 16, new byte[64 * 16 * 4]) };
        for (var x = 0; x < 4; x++)
            source.CreateTile(new Vector2I(x, 0));
        _set = new TileSet();
        _set.AddSource(source);
        _set.AddPhysicsLayer();
        source.GetOrCreateTileData(new Vector2I(0, 0)).Collision.Add(TileCollisionPolygon.FullTile(_set.TileSize));
        source.GetOrCreateTileData(new Vector2I(1, 0)).AddCollisionPolygon(0, [new(-8, 8), new(8, -8), new(8, 8)]);
        source.GetOrCreateTileData(new Vector2I(2, 0)).YSortOrigin = 16;
        source.GetOrCreateTileData(new Vector2I(3, 0)).ZIndex = 2;
        _set.NotifyChanged();
    }

    private World World => _h.Tree.World;

    public void Dispose()
    {
        _server.Dispose();
        _h.Dispose();
    }

    private void Step()
    {
        _h.Run(1);
        _server.Process(new GameTime { DeltaTime = PhysicsHarness2D.Step });
    }

    // Solid cells from (0, 0) on, to the right.
    private TileMap Floor(int cells)
    {
        var map = new TileMap { TileSet = _set };
        for (var x = 0; x < cells; x++)
            map.SetCell(new Vector2I(x, 0), 0, Vector2I.Zero);
        return map;
    }

    private Entity Spawn(TileMap map, Vector2 position) => World.Spawn(new LocalTransform2D(position), new TileLayer(ResourceHandle.Of(map)));

    private Entity At(Vector2 point) => _h.Query.RayCast(point - new Vector2(0, 40), point + new Vector2(0, 40), out var hit) ? hit.Entity : Entity.Null;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALayerHasTheVerticesOfTheNodes(bool sorted)
    {
        var node = new TileMapLayer { TileSet = _set, Position = new Vector2(-30, 7), Scale = new Vector2(1.5f), Modulate = new Vector4(1f, 0.5f, 1f, 0.5f), YSortEnabled = sorted, YSortOrigin = 3 };
        for (var y = -3; y < 40; y++)
        {
            for (var x = 0; x < 70; x++)
                node.SetCell(new Vector2I(x, y), 0, new Vector2I((x * 3 + y * y) & 3, 0), ((x ^ y) & 7) << 12);
        }

        _h.Add(node);
        Step();
        var (vertices, indices, batches) = (_server.Frame.Vertices.ToArray(), _server.Frame.Indices.ToArray(), _server.Frame.Batches.ToArray());
        Assert.InRange(vertices.Length, 1000, 70 * 43 * 4 - 1); // what is not seen is left out
        node.Visible = false;
        World.Spawn(new LocalTransform2D(node.Position, 0f, node.Scale), new TileLayer(ResourceHandle.Of(TileMap.From(node))) { Color = new Color(1f, 0.5f, 1f, 0.5f) });
        Step();
        Assert.Equal(indices, _server.Frame.Indices.ToArray());
        var actual = _server.Frame.Vertices.ToArray();
        Assert.Equal(vertices.Select(v => v.Uv), actual.Select(v => v.Uv));
        Assert.Equal(vertices.Select(v => v.Color), actual.Select(v => v.Color));
        Assert.All(vertices.Zip(actual), pair => Assert.True(Vector2.Distance(pair.First.Position, pair.Second.Position) < 1e-3f));
        Assert.Equal(batches.Select(b => (b.FirstIndex, b.IndexCount, b.Texture, b.Sampler)), _server.Frame.Batches.Select(b => (b.FirstIndex, b.IndexCount, b.Texture, b.Sampler)));
    }

    [Fact]
    public void WhoWalksBehindATreeIsDrawnBeforeIt()
    {
        var map = new TileMap { TileSet = _set, YSortEnabled = true };
        map.SetCell(new Vector2I(2, 2), 0, new Vector2I(2, 0)); // its row is at 40, sorted at 56
        Spawn(map, new Vector2(0, 0));
        var hero = Texture2D.FromPixels(8, 8, new byte[256]);
        var walker = World.Spawn(new LocalTransform2D(new Vector2(40, 50)), new Sprite(ResourceHandle.Of(hero)), new DrawOrder { Sort = DepthSort.ByY });
        Step();
        Assert.Same(hero, _server.Frame.Batches[0].Texture);
        World.Get<LocalTransform2D>(walker).Translation.Y = 60;
        Step();
        Assert.Same(hero, _server.Frame.Batches[1].Texture);
        map.YSortEnabled = false; // all of it at the place of the entity
        World.Get<LocalTransform2D>(walker).Translation.Y = -1;
        Step();
        Assert.Same(hero, _server.Frame.Batches[1].Texture);
    }

    [Fact]
    public void WhatIsPaintedShowsOnEveryLayerOfTheMap()
    {
        var map = Floor(3);
        var first = Spawn(map, default);
        var second = Spawn(map, new Vector2(0, 100));
        Step();
        Assert.Equal(2 * 3 * 4, _server.Frame.VertexCount);
        map.SetCell(new Vector2I(20, 0), 0, new Vector2I(1, 0));
        map.EraseCell(new Vector2I(0, 0));
        Step();
        Assert.Equal(2 * 3 * 4, _server.Frame.VertexCount);
        World.Get<TileLayer>(second).Visible = false;
        World.Get<TileLayer>(first).Color.A = 0f;
        Step();
        Assert.Equal(0, _server.Frame.VertexCount);
    }

    private CanvasVertex[] Drawn()
    {
        Step();
        return _server.Frame.Vertices.ToArray();
    }

    [Fact]
    public void ALayerIsOneDrawAndTilesInFrontAreAfterTheRest()
    {
        var map = new TileMap { TileSet = _set };
        for (var y = 0; y < 15; y++)
        {
            for (var x = 0; x < 20; x++)
                map.SetCell(new Vector2I(x, y), 0, new Vector2I((x + y) & 1, 0));
        }

        map.SetCell(new Vector2I(0, 0), 0, new Vector2I(3, 0)); // its z is 2
        Spawn(map, default);
        var hero = Texture2D.FromPixels(8, 8, new byte[256]);
        World.Spawn(new LocalTransform2D(new Vector2(8, 8)), new Sprite(ResourceHandle.Of(hero)), new DrawOrder(1));
        Step();
        var batches = _server.Frame.Batches;
        Assert.Equal([299 * 6, 6, 6], batches.Select(batch => batch.IndexCount));
        Assert.Same(hero, batches[1].Texture);
    }

    [Fact]
    public void FlipsAndTransposeTurnTheTileWhereItIs()
    {
        _set.GetSource(0)!.UseTexturePadding = false;
        var map = new TileMap { TileSet = _set };
        var tile = new Vector2I(1, 0); // 16 to 32 of 64 pixels
        map.SetCell(new Vector2I(0, 0), 0, tile);
        map.SetCell(new Vector2I(2, 0), 0, tile, TileSetAtlasSource.TransformFlipH);
        map.SetCell(new Vector2I(4, 0), 0, tile, TileSetAtlasSource.TransformFlipV);
        map.SetCell(new Vector2I(6, 0), 0, tile, TileSetAtlasSource.TransformTranspose);
        Spawn(map, default);
        var vertices = Drawn();
        Assert.Equal(16, vertices.Length);
        Vector2 Uv(int cell, int x, int y) => Assert.Single(vertices, v => v.Position == new Vector2((cell + x) * 16, y * 16)).Uv;
        Vector2[] Corners(int cell) => [Uv(cell, 0, 0), Uv(cell, 1, 0), Uv(cell, 0, 1)];
        Assert.Equal([new(0.25f, 0), new(0.5f, 0), new(0.25f, 1)], Corners(0));
        Assert.Equal([new(0.5f, 0), new(0.25f, 0), new(0.5f, 1)], Corners(2));
        Assert.Equal([new(0.25f, 1), new(0.5f, 1), new(0.25f, 0)], Corners(4));
        Assert.Equal([new(0.25f, 0), new(0.25f, 1), new(0.5f, 0)], Corners(6));
    }

    [Fact]
    public void CellsWithoutTheirTileAreKeptAndShownWhenItIsThere()
    {
        var map = new TileMap { TileSet = _set };
        map.SetCell(new Vector2I(0, 0), 7, Vector2I.Zero); // no source 7
        map.SetCell(new Vector2I(1, 0), 0, new Vector2I(0, 5)); // not a tile
        map.SetCell(new Vector2I(2, 0), 0, new Vector2I(1, 0));
        Spawn(map, default);
        Assert.Equal(4, Drawn().Length);
        Assert.Equal((3, 7), (map.UsedCellCount, map.GetCellSourceId(default)));

        var source = _set.GetSource(0)!;
        source.GetOrCreateTileData(new Vector2I(1, 0)).Modulate = new Vector4(1, 0, 0, 1);
        Assert.Equal(new Vector4(1, 0, 0, 1), Drawn()[0].Color);
        _set.AddSource((TileSetAtlasSource)source.Duplicate(), 7);
        Assert.Equal(8, Drawn().Length);
    }

    [Fact]
    public void TheTilesAreSolidAndAreTheEntity()
    {
        var map = Floor(40);
        var floor = Spawn(map, new Vector2(-320, 0));
        var box = World.Spawn(new LocalTransform2D(new Vector2(0, -60)), new Body2D(BodyMode.Dynamic) { ReportsContacts = true },
            new Collider2D(new RectangleShape2D { Size = new Vector2(20) }), default(BodyVelocity2D));
        var contacts = World.ReadEvents<ContactBegan>();
        _h.RunSeconds(2);
        Assert.InRange(World.Read<LocalTransform2D>(box).Translation.Y, -10.6f, -9.4f);
        Assert.Contains(new ContactBegan(box, floor), contacts.Read().ToArray());
        Assert.Equal(floor, At(new Vector2(-300, 0)));
        Assert.Equal(1 + 3, _h.Space.ObjectCount); // three chunks of 16
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);

        for (var x = 16; x < 24; x++)
            map.EraseCell(new Vector2I(x, 0));
        _h.RunSeconds(0.5f);
        Assert.True(World.Read<LocalTransform2D>(box).Translation.Y > 50f); // nothing holds it any more
    }

    [Fact]
    public void ACharacterStandsOnTiles()
    {
        Spawn(Floor(40), new Vector2(-320, 0));
        var hero = World.Spawn(new LocalTransform2D(new Vector2(0, -60)), new Body2D(BodyMode.Kinematic), new Collider2D(new RectangleShape2D { Size = new Vector2(20) }),
            new BodyVelocity2D(new Vector2(0, 200)), new Character2D());
        _h.RunSeconds(1);
        Assert.InRange(World.Read<LocalTransform2D>(hero).Translation.Y, -12f, -9.4f); // it keeps its safe margin
        Assert.True(World.Read<Character2D>(hero).OnFloor);
    }

    [Fact]
    public void BodiesFollowTheEntityAndEndWithIt()
    {
        var map = Floor(4);
        var one = Spawn(map, default);
        var two = Spawn(map, new Vector2(200, 0));
        _h.Run(1);
        Assert.Equal((one, two), (At(new Vector2(30, 0)), At(new Vector2(230, 0))));

        World.Get<LocalTransform2D>(one).Translation = new Vector2(0, 100);
        World.Get<LocalTransform2D>(two).Scale = new Vector2(2f);
        _h.Run(1);
        Assert.Equal(two, At(new Vector2(320, 0)));
        Assert.True(_h.Query.RayCast(new Vector2(30, 0), new Vector2(30, 200), out var hit));
        Assert.Equal(100f, hit.Position.Y, 0.1f);

        World.Get<TileLayer>(two).Collides = false;
        _h.Run(1);
        Assert.Equal(1, _h.Space.ObjectCount);
        World.Get<TileLayer>(two).Collides = true;
        World.Despawn(one);
        _h.Run(1);
        Assert.Equal((Entity.Null, two), (At(new Vector2(30, 100)), At(new Vector2(320, 0))));

        _set.PhysicsLayers[0].CollisionLayer = 0;
        _h.Run(1);
        Assert.Equal(Entity.Null, At(new Vector2(320, 0)));
        _set.PhysicsLayers.Clear();
        _set.NotifyChanged();
        _h.Run(1);
        Assert.Equal(0, _h.Space.ObjectCount);
    }

    [Fact]
    public void AMapForLookingAtMakesNoPhysics()
    {
        var map = Floor(4);
        map.TileSet = new TileSet();
        map.TileSet.AddSource((TileSetAtlasSource)_set.Sources[0].Duplicate());
        Spawn(map, default);
        World.Spawn(new LocalTransform2D(), new TileLayer(ResourceHandle.Of(Floor(4))) { Collides = false });
        Step();
        Assert.Null(_h.Tree.Root.World2D.PhysicsSpace);
        Assert.Equal(2 * 4 * 4, _server.Frame.VertexCount);
    }

    [Fact]
    public void ACellIsFoundFromAPlaceInTheWorld()
    {
        var map = Floor(4);
        Spawn(map, new Vector2(100, 50));
        _h.Run(1);
        Assert.True(_h.Query.RayCast(new Vector2(120, 0), new Vector2(120, 200), out var hit));
        var inverse = GlobalTransform2D.From(World.Read<LocalTransform2D>(hit.Entity)).Value.AffineInverse();
        Assert.True(map.GetCoordsForCollision(inverse * hit.Position, inverse.TransformDirection(hit.Normal), out var cell));
        Assert.Equal(new Vector2I(1, 0), cell);
    }

    [Fact]
    public void ASceneHoldsTheCells()
    {
        var map = Floor(40);
        (map.YSortEnabled, map.YSortOrigin) = (true, 4);
        using var world = new World();
        var ids = new Dictionary<string, Entity> { ["Ground"] = world.Spawn(new LocalTransform2D(), new TileLayer(ResourceHandle.Of(map)) { Collides = false }) };
        using var other = new World();
        var layer = other.Read<TileLayer>(EntityScene.Parse(EntityScene.FromWorld(world, ids).ToJson()).Spawn(other)["Ground"]);
        var read = layer.Map.Value!;
        Assert.Equal((false, true, 4, 40), (layer.Collides, read.YSortEnabled, read.YSortOrigin, read.UsedCellCount));
        Assert.Equal(map.TileMapData, read.TileMapData);
        Assert.Single(read.TileSet!.PhysicsLayers);
    }

    [Fact]
    public void ScrollingAndPaintingAllocateNothing()
    {
        var map = Floor(200);
        for (var y = 1; y < 60; y++)
        {
            for (var x = 0; x < 200; x++)
                map.SetCell(new Vector2I(x, y), 0, new Vector2I((x + y) & 3, 0));
        }

        var layer = Spawn(map, default);
        World.Get<TileLayer>(layer).Collides = false; // Box2D allocates in its steps
        var frame = 0;
        Step();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            frame++;
            World.Get<LocalTransform2D>(layer).Translation = new Vector2(-(frame % 200) * 8, -frame % 100);
            map.SetCell(new Vector2I(20, 10), 0, new Vector2I((frame & 1) + 2, 0));
            Step();
        }));
    }

    [Fact]
    public void TilesThatStayAsTheyAreAllocateNothing()
    {
        Spawn(Floor(100), new Vector2(0, 200));
        _h.Run(5);
        PhysicsSpace2D.MeasureLibraryAllocations = true;
        try
        {
            Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(1), excluded: () => _h.Space.LibraryAllocatedBytes));
        }
        finally
        {
            PhysicsSpace2D.MeasureLibraryAllocations = false;
        }
    }
}
