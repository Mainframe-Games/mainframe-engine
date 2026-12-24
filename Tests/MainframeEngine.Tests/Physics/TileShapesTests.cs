using System.Numerics;
using static Box2D.NET.B2Ids;

namespace MainframeEngine.Tests.Physics;

/// <summary>The collision shapes of a <see cref="TileMap"/>: full tiles merged into rectangles, concave polygons in convex pieces of at most eight points, flips.</summary>
public sealed class TileShapesTests
{
    private static readonly Vector2[] s_l = [new(-8, -8), new(-4, -8), new(-4, 0), new(0, 0), new(0, 2), new(4, 2), new(8, 2), new(8, 8), new(0, 8), new(-8, 8)];

    // 16 px tiles: (0,0) is a full square, (1,0) a concave "L", (2,0) a slope, (3,0) has no collision.
    private static TileMap Map()
    {
        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(64, 16, new byte[64 * 16 * 4]) };
        for (var x = 0; x < 4; x++)
            source.CreateTile(new Vector2I(x, 0));
        var set = new TileSet();
        set.AddSource(source);
        set.AddPhysicsLayer();
        source.GetOrCreateTileData(new Vector2I(0, 0)).Collision.Add(TileCollisionPolygon.FullTile(set.TileSize));
        source.GetOrCreateTileData(new Vector2I(1, 0)).AddCollisionPolygon(0, s_l);
        source.GetOrCreateTileData(new Vector2I(2, 0)).AddCollisionPolygon(0, [new(-8, 8), new(8, -8), new(8, 8)]);
        set.NotifyChanged();
        return new TileMap { TileSet = set };
    }

    // The points of each shape of a chunk, in pixels.
    private static List<Vector2[]> Shapes(TileMap map, int chunk)
    {
        var shapes = new List<ShapeGeometry2D>();
        new TileShapes().Collect(map, map.Chunks[chunk], 0, Vector2.One, 1f, shapes);
        return [.. shapes.Select(static shape => Enumerable.Range(0, shape.Polygon.count).Select(i => new Vector2(shape.Polygon.vertices[i].X, shape.Polygon.vertices[i].Y)).ToArray())];
    }

    [Fact]
    public void FullTilesMergeIntoOneRectanglePerRunAndChunk()
    {
        var map = Map();
        for (var x = 0; x < 20; x++)
            map.SetCell(new Vector2I(x, 0), 0, Vector2I.Zero); // a floor across two chunks
        for (var y = 1; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
                map.SetCell(new Vector2I(x, y), 0, Vector2I.Zero); // a 4 × 3 block under its start
        }

        map.SetCell(new Vector2I(8, 8), 0, new Vector2I(3, 0));
        Assert.Equal(2, Shapes(map, 0).Count); // a run of 16 cells, and the block
        var rest = Assert.Single(Shapes(map, 1));
        Assert.Equal((new Vector2(256, 0), new Vector2(320, 16)), (rest.Aggregate(Vector2.Min), rest.Aggregate(Vector2.Max)));
    }

    [Fact]
    public void ConcavePolygonsSplitIntoConvexPiecesOfAtMostEightPoints()
    {
        var pieces = new List<Vector2[]>();
        Assert.False(TilePolygons.IsConvex(s_l));
        Assert.True(TilePolygons.Decompose(s_l, pieces));
        Assert.InRange(pieces.Count, 2, 4); // fewer pieces than the 8 triangles
        Assert.All(pieces, piece => Assert.True(piece.Length <= 8 && TilePolygons.IsConvex(piece)));
        Assert.Equal(MathF.Abs(Area(s_l)), pieces.Sum(piece => MathF.Abs(Area(piece))), 2);

        var map = Map();
        map.SetCell(new Vector2I(2, 2), 0, new Vector2I(1, 0));
        Assert.InRange(Shapes(map, 0).Count, 2, 4); // the cell's offset may triangulate differently
    }

    [Fact]
    public void FlippedTilesFlipTheirPolygons()
    {
        var map = Map();
        map.SetCell(new Vector2I(0, 0), 0, new Vector2I(2, 0)); // rises to the right
        map.SetCell(new Vector2I(2, 0), 0, new Vector2I(2, 0), TileSetAtlasSource.TransformFlipH); // rises to the left
        var shapes = Shapes(map, 0);
        Assert.Equal(new Vector2(16, 0), shapes[0].MinBy(point => point.Y));
        Assert.Equal(new Vector2(32, 0), shapes[1].MinBy(point => point.Y));
    }

    private static float Area(Vector2[] points)
    {
        var area = 0f;
        for (var i = 0; i < points.Length; i++)
            area += points[i].X * points[(i + 1) % points.Length].Y - points[(i + 1) % points.Length].X * points[i].Y;
        return area / 2;
    }
}
