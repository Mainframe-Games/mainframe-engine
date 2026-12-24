namespace MainframeEngine.Tests.Navigation;

/// <summary>What is read from the tiles of a map: solid cells from collision and custom data, weights from custom data, and why nothing is read.</summary>
public sealed class TileMapNavigationTests
{
    // 16 px tiles: (0,0) wall (collision on physics layer 0), (1,0) fence (collision on layer 1), (2,0) rock ("solid" true),
    // (3,0) mud ("weight" 3), (4,0) floor (nothing).
    internal static readonly Vector2I Wall = new(0, 0), Fence = new(1, 0), Rock = new(2, 0), Mud = new(3, 0), Floor = new(4, 0);

    internal static TileSet MakeTileSet(CustomDataType solidType = CustomDataType.Bool)
    {
        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(80, 16, new byte[80 * 16 * 4]) };
        for (var x = 0; x < 5; x++)
            source.CreateTile(new Vector2I(x, 0));
        var set = new TileSet();
        set.AddSource(source);
        set.AddPhysicsLayer();
        set.AddPhysicsLayer();
        var solid = set.AddCustomDataLayer("solid", solidType);
        var weight = set.AddCustomDataLayer("weight", CustomDataType.Float);
        source.GetOrCreateTileData(Wall).Collision.Add(TileCollisionPolygon.FullTile(set.TileSize));
        source.GetOrCreateTileData(Fence).Collision.Add(TileCollisionPolygon.FullTile(set.TileSize, physicsLayer: 1));
        source.GetOrCreateTileData(Rock).SetCustomData(solid, solidType == CustomDataType.Bool ? "true" : "rock");
        source.GetOrCreateTileData(Mud).SetCustomData(weight, 3.0);
        set.NotifyChanged();
        return set;
    }

    internal static TileMap Map(Rect2I floor)
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        for (var y = floor.Position.Y; y < floor.End.Y; y++)
            for (var x = floor.Position.X; x < floor.End.X; x++)
                map.SetCell(new Vector2I(x, y), 0, Floor);
        return map;
    }

    private static AStarGrid2D Read(TileMap map, int physics, string solid, string weight, out string? error)
    {
        var cells = new AStarGrid2D { Region = map.GetUsedRect() };
        cells.Update();
        var read = TileMapWalls.Read(map, physics, solid, weight, cells, [], out error);
        Assert.Equal(error is null, read);
        return cells;
    }

    [Fact]
    public void CollisionOnThePhysicsLayerTheSolidDataAndWeightsAreRead()
    {
        var map = Map(new Rect2I(0, 0, 6, 1));
        map.SetCell(new Vector2I(0, 0), 0, Wall);
        map.SetCell(new Vector2I(1, 0), 0, Fence);
        map.SetCell(new Vector2I(2, 0), 0, Rock);
        map.SetCell(new Vector2I(3, 0), 0, Mud);
        static string Row(AStarGrid2D cells) => string.Concat(Enumerable.Range(0, 6).Select(x => cells.IsPointSolid(new Vector2I(x, 0)) ? '#' : '.'));

        var cells = Read(map, 0, "solid", "weight", out _);
        Assert.Equal("#.#...", Row(cells)); // the fence is on the other layer
        Assert.Equal((3f, 1f), (cells.GetPointWeightScale(new Vector2I(3, 0)), cells.GetPointWeightScale(new Vector2I(4, 0))));
        cells = Read(map, 1, "", "", out _);
        Assert.Equal(".#....", Row(cells));
        Assert.Equal(1f, cells.GetPointWeightScale(new Vector2I(3, 0)));
    }

    [Fact]
    public void WhatCannotBeReadLeavesTheGridWalkableAndSaysWhy()
    {
        var map = new TileMap { TileSet = MakeTileSet(CustomDataType.String) };
        map.SetCell(Vector2I.Zero, 0, Wall);
        void Fails(string solid, string weight, int physics, string why)
        {
            Assert.Equal(0, Read(map, physics, solid, weight, out var error).SolidCount);
            Assert.Contains(why, error);
        }

        Fails("solid", "", 0, "'solid' is String, not Bool");
        Fails("", "cost", 0, "no custom data layer named 'cost'");
        Fails("", "solid", 0, "'solid' is String, not Float");
        Fails("", "", 2, "no physics layer 2");
        map.TileSet!.TileShape = TileShape.Isometric;
        Fails("", "", 0, "square tiles only");
        map.TileSet.TileShape = TileShape.Square;
        Assert.Equal(1, Read(map, 0, "", "", out _).SolidCount);
    }
}
