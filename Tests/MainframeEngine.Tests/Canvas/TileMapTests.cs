using System.Buffers.Binary;
using System.Numerics;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Canvas;

/// <summary>The cells of a <see cref="TileMap"/> (chunks, coordinates, their data in a file) and its tile set (padding, opaque regions, alternatives, custom data).</summary>
public sealed class TileMapTests
{
    // A 4×2 atlas of 16 px tiles; every tile a solid colour (red, green, blue, white / ...), all created.
    internal static TileSet MakeTileSet(bool padding = false)
    {
        var pixels = new byte[64 * 32 * 4];
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 64; x++)
            {
                var tile = x / 16 + y / 16 * 4;
                var i = (y * 64 + x) * 4;
                pixels[i] = (byte)(tile * 30);
                pixels[i + 1] = (byte)(255 - tile * 30);
                pixels[i + 2] = (byte)(x % 16 * 16);
                pixels[i + 3] = 255;
            }

        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(64, 32, pixels), UseTexturePadding = padding };
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 4; x++)
                source.CreateTile(new Vector2I(x, y));
        var set = new TileSet();
        set.AddSource(source);
        return set;
    }

    [Fact]
    public void CellsAreStoredInChunksAndEmptyChunksAreRemoved()
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        map.SetCell(new Vector2I(0, 0), 0, new Vector2I(1, 0));
        map.SetCell(new Vector2I(-1, -1), 0, new Vector2I(2, 1), TileSetAtlasSource.TransformFlipH);
        map.SetCell(new Vector2I(-17, 40), 0, new Vector2I(0, 0));
        Assert.Equal(3, map.UsedCellCount);
        Assert.Equal(3, map.ChunkCount); // (0,0), (-1,-1), (-2,2)

        Assert.Equal(0, map.GetCellSourceId(new Vector2I(0, 0)));
        Assert.Equal(new Vector2I(2, 1), map.GetCellAtlasCoords(new Vector2I(-1, -1)));
        Assert.Equal(TileSetAtlasSource.TransformFlipH, map.GetCellAlternativeTile(new Vector2I(-1, -1)));
        Assert.True(map.IsCellFlippedH(new Vector2I(-1, -1)));
        Assert.False(map.IsCellFlippedV(new Vector2I(-1, -1)));
        Assert.Equal(-1, map.GetCellSourceId(new Vector2I(5, 5)));
        Assert.Equal(new Vector2I(-1, -1), map.GetCellAtlasCoords(new Vector2I(5, 5)));
        Assert.Equal(-1, map.GetCellAlternativeTile(new Vector2I(5, 5)));
        Assert.Null(map.GetCellTileData(new Vector2I(5, 5)));
        Assert.NotNull(map.GetCellTileData(new Vector2I(0, 0)));

        map.EraseCell(new Vector2I(-1, -1));
        map.SetCell(new Vector2I(-17, 40)); // source -1 erases
        Assert.Equal(1, map.UsedCellCount);
        Assert.Equal(1, map.ChunkCount);
        map.Clear();
        Assert.Equal((0, 0), (map.UsedCellCount, map.ChunkCount));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.SetCell(new Vector2I(40000, 0), 0, Vector2I.Zero));
    }

    [Fact]
    public void ChangedFiresForEveryCellEdit()
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        var changes = 0;
        map.Changed += () => changes++;
        map.SetCell(new Vector2I(1, 1), 0, Vector2I.Zero);
        map.SetCell(new Vector2I(1, 1), 0, Vector2I.Zero); // same cell: no change
        map.EraseCell(new Vector2I(1, 1));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void CoordinatesFollowGodot()
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        Assert.Equal(new Vector2(8, 8), map.MapToLocal(Vector2I.Zero));
        Assert.Equal(new Vector2(-8, 24), map.MapToLocal(new Vector2I(-1, 1)));
        Assert.Equal(new Vector2I(0, 0), map.LocalToMap(new Vector2(15.9f, 0)));
        Assert.Equal(new Vector2I(-1, -1), map.LocalToMap(new Vector2(-0.1f, -16)));
        Assert.Equal(new Vector2I(-2, 1), map.LocalToMap(new Vector2(-16.5f, 16)));
        Assert.Equal(new Vector2I(3, 4), TileMap.GetNeighborCell(new Vector2I(3, 3), TileCellNeighbor.BottomSide));
        Assert.Equal(new Vector2I(4, 2), TileMap.GetNeighborCell(new Vector2I(3, 3), TileCellNeighbor.TopRightCorner));
        Assert.Equal(new Vector2I(3, 3), TileMap.GetNeighborCell(new Vector2I(3, 3), TileCellNeighbor.RightCorner)); // not a square neighbour
    }

    [Fact]
    public void UsedCellsAndRectCoverEveryChunk()
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        map.SetCell(new Vector2I(-3, 2), 0, new Vector2I(0, 0));
        map.SetCell(new Vector2I(20, -5), 0, new Vector2I(1, 0), TileSetAtlasSource.TransformTranspose);
        map.SetCell(new Vector2I(4, 4), 0, new Vector2I(1, 0));
        Assert.Equal(new Rect2I(-3, -5, 24, 10), map.GetUsedRect());

        var cells = new List<Vector2I>();
        Assert.Equal(3, map.GetUsedCells(cells));
        Assert.Equal([new(20, -5), new(-3, 2), new(4, 4)], cells); // chunk order: (1,-1), (-1,0), (0,0)
        cells.Clear();
        Assert.Equal(2, map.GetUsedCellsById(cells, atlasCoords: new Vector2I(1, 0)));
        cells.Clear();
        Assert.Equal(1, map.GetUsedCellsById(cells, 0, new Vector2I(1, 0), alternative: 0));
        Assert.Equal(new Vector2I(4, 4), cells[0]);
        Assert.Equal(default, new TileMap().GetUsedRect());
    }

    [Fact]
    public void RechunkingKeepsEveryCell()
    {
        var map = new TileMap { TileSet = MakeTileSet() };
        for (var i = -20; i < 20; i++)
            map.SetCell(new Vector2I(i, i * 2), 0, new Vector2I(i & 3, 0));
        Assert.Equal(40, map.UsedCellCount);
        var before = Snapshot(map);
        map.RenderingQuadrantSize = 5;
        Assert.Equal(40, map.UsedCellCount);
        Assert.Equal(before, Snapshot(map));
        Assert.True(map.ChunkCount > 10);
    }

    private static Dictionary<Vector2I, TileCell> Snapshot(TileMap map)
    {
        var cells = new List<Vector2I>();
        map.GetUsedCells(cells);
        return cells.ToDictionary(c => c, map.GetCell);
    }

    [Fact]
    public void TexturePaddingCopiesEdgesAroundEveryTile()
    {
        var set = MakeTileSet(padding: true);
        var source = set.GetSource(0)!;
        Assert.True(source.TryGetRuntimeRegion(new Vector2I(1, 1), out var padded, out var region));
        Assert.Equal((4 * 18, 2 * 18), (padded.Width, padded.Height));
        Assert.Equal(new Rect2(19, 19, 16, 16), region);
        var (rgba, w, _) = padded.DecodePixels();
        var (src, sw, _) = source.Texture!.DecodePixels();
        int Px(byte[] p, int width, int x, int y) => BitConverter.ToInt32(p, (y * width + x) * 4);
        // The padding pixel left of tile (1,1) repeats its first column, the one above repeats its first row.
        Assert.Equal(Px(src, sw, 16, 16), Px(rgba, w, 18, 19));
        Assert.Equal(Px(src, sw, 16, 16), Px(rgba, w, 19, 18));
        Assert.Equal(Px(src, sw, 31, 31), Px(rgba, w, 35, 35));
        Assert.Equal(Px(src, sw, 31, 31), Px(rgba, w, 34, 34));
        Assert.Equal(Px(src, sw, 20, 20), Px(rgba, w, 23, 23));
    }

    [Fact]
    public void OpaqueRegionsCreateTiles()
    {
        var pixels = new byte[48 * 16 * 4];
        pixels[(3 * 48 + 2) * 4 + 3] = 255;      // one pixel in tile (0,0)
        pixels[(15 * 48 + 47) * 4 + 3] = 1;      // the last pixel of tile (2,0)
        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(48, 16, pixels) };
        Assert.Equal(2, source.CreateTilesFromOpaqueRegions());
        Assert.True(source.HasTile(new Vector2I(0, 0)));
        Assert.False(source.HasTile(new Vector2I(1, 0)));
        Assert.True(source.HasTile(new Vector2I(2, 0)));
        Assert.Equal(0, source.CreateTilesFromOpaqueRegions());
    }

    [Fact]
    public void AlternativesAndOverridesResolveToTheirData()
    {
        var source = new TileSetAtlasSource();
        source.CreateTile(new Vector2I(1, 2));
        Assert.Same(source.GetTileData(new Vector2I(1, 2)), source.GetTileData(new Vector2I(1, 2), TileSetAtlasSource.TransformFlipV));
        var data = source.GetOrCreateTileData(new Vector2I(1, 2));
        data.Probability = 0.25f;
        var alt = source.CreateAlternativeTile(new Vector2I(1, 2));
        Assert.Equal(1, alt);
        source.GetOrCreateTileData(new Vector2I(1, 2), alt).Modulate = new Vector4(0, 1, 0, 1);
        Assert.Equal(0.25f, source.GetTileData(new Vector2I(1, 2), alt | TileSetAtlasSource.TransformFlipH).Probability); // copied from the base
        Assert.Equal(new Vector4(0, 1, 0, 1), source.GetTileData(new Vector2I(1, 2), alt).Modulate);
        var alternatives = new List<int>();
        Assert.Equal(2, source.GetAlternativeTiles(new Vector2I(1, 2), alternatives));
        Assert.Equal([0, 1], alternatives);
        source.RemoveTile(new Vector2I(1, 2));
        Assert.Empty(source.TileOverrides);
    }

    [Fact]
    public void CustomDataIsTypedAndParsedOnce()
    {
        var set = new TileSet();
        Assert.Equal(0, set.AddCustomDataLayer("damage", CustomDataType.Int));
        Assert.Equal(1, set.AddCustomDataLayer("surface", CustomDataType.String));
        set.AddCustomDataLayer("solid", CustomDataType.Bool);
        set.AddCustomDataLayer("push", CustomDataType.Vector2);
        set.AddCustomDataLayer("tint", CustomDataType.Color);
        Assert.Equal(1, set.GetCustomDataLayerByName("surface"));
        Assert.Equal(-1, set.GetCustomDataLayerByName("missing"));

        var data = new TileData();
        data.SetCustomData(0, 12L);
        data.SetCustomData(1, "grass");
        data.SetCustomData(2, true);
        data.SetCustomData(3, new Vector2(1.5f, -2));
        data.SetCustomData(4, new Vector4(0.25f, 0.5f, 0.75f, 1));
        Assert.Equal(["12", "grass", "true", "1.5,-2", "0.25,0.5,0.75,1"], data.CustomData);
        Assert.Equal(12L, data.GetCustomInt(0));
        Assert.Equal(12.0, data.GetCustomFloat(0));
        Assert.Equal("grass", data.GetCustomString(1));
        Assert.True(data.GetCustomBool(2));
        Assert.Equal(new Vector2(1.5f, -2), data.GetCustomVector2(3));
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1), data.GetCustomColor(4));
        Assert.False(data.GetCustomBool(9));
        Assert.Equal(new Vector4(0, 0, 0, 1), data.GetCustomColor(9));

        _ = data.GetCustomInt(0);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 1000; i++)
                _ = data.GetCustomInt(0) + (data.GetCustomBool(2) ? 1 : 0) + data.GetCustomVector2(3).X;
        }));
    }

    [Fact]
    public void CellsAreOneSortedBase64LinePerChunk()
    {
        var map = new TileMap();
        map.SetCell(new Vector2I(16, 0), 0, new Vector2I(3, 0));
        map.SetCell(new Vector2I(1, 0), 0, new Vector2I(2, 1), TileSetAtlasSource.TransformFlipH | 3);
        map.SetCell(new Vector2I(0, 0), 0, new Vector2I(1, 0));
        map.SetCell(new Vector2I(-1, -1), 2, new Vector2I(0, 0));
        var chunks = map.TileMapData;
        Assert.Equal(3, chunks.Length); // (-1,-1), (0,0), (1,0): by y, then x
        var first = Convert.FromBase64String(chunks[0]);
        Assert.Equal((2 + 12, 1, -1, 2), (first.Length, BinaryPrimitives.ReadUInt16LittleEndian(first), BinaryPrimitives.ReadInt16LittleEndian(first.AsSpan(2)), BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(6))));
        Assert.Equal(2 + 2 * 12, Convert.FromBase64String(chunks[1]).Length);

        var copy = new TileMap { TileMapData = chunks };
        Assert.Equal(Snapshot(map), Snapshot(copy));
        Assert.Equal(new TileCell(0, new Vector2I(2, 1), TileSetAtlasSource.TransformFlipH | 3), copy.GetCell(new Vector2I(1, 0)));
        Assert.True(TypeRegistry.Get(typeof(TileMap))!.FindProperty("TileMapData")!.Hints.Storage); // not for an inspector
        Assert.Empty(new TileMap().TileMapData);
    }

    [Fact]
    public void AGodotTileMapDataArrayDecodes()
    {
        // Godot 4.3's tile_map_data: u16 format 0, then (x, y, source, atlas x, atlas y, alternative) per cell, any chunk.
        var bytes = new byte[2 + 3 * 12];
        TileMapDataCodec.WriteRecord(bytes.AsSpan(2), 0, 0, new TileCell(1, new Vector2I(4, 2)));
        TileMapDataCodec.WriteRecord(bytes.AsSpan(14), -5, 30, new TileCell(0, new Vector2I(0, 7), TileSetAtlasSource.TransformTranspose));
        TileMapDataCodec.WriteRecord(bytes.AsSpan(26), 40, -2, new TileCell(3, new Vector2I(1, 1), 2));
        Assert.Equal([0, 0, 0, 0, 0, 0, 1, 0, 4, 0, 2, 0, 0, 0], bytes.AsSpan(0, 14).ToArray());

        var map = new TileMap();
        TileMapDataCodec.DecodeRecords(map, bytes);
        Assert.Equal(3, map.UsedCellCount);
        Assert.Equal(new TileCell(1, new Vector2I(4, 2)), map.GetCell(Vector2I.Zero));
        Assert.True(map.IsCellTransposed(new Vector2I(-5, 30)));
        Assert.Equal(2, map.GetCellAlternativeTile(new Vector2I(40, -2)));
        Assert.Equal(3, map.ChunkCount);
    }

    [Fact]
    public void BadOrNewerDataIsSkipped()
    {
        var map = new TileMap();
        map.TileMapData = ["not base64!", Convert.ToBase64String([9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])];
        Assert.Equal(0, map.UsedCellCount);
    }
}
