using System.Numerics;
using System.Runtime.InteropServices;
using Box2D.NET;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Hulls;
using static Box2D.NET.B2Types;

namespace MainframeEngine;

/// <summary>
/// The collision shapes of a <see cref="TileMap"/>'s chunk, for the bodies of nodes and of entities. Full-tile squares merge into one
/// rectangle per run of cells (rows, then equal runs below), other polygons become convex pieces of at most eight points.
/// </summary>
internal sealed class TileShapes
{
    private readonly List<Vector2[]> _pieces = [];
    private readonly List<Vector2> _points = [];
    private bool[] _full = [];

    /// <summary>Adds the shapes on physics layer <paramref name="layer"/> of the tile set to <paramref name="shapes"/>.</summary>
    public void Collect(TileMap map, TileChunk chunk, int layer, Vector2 scale, float pixelsPerMeter, List<ShapeGeometry2D> shapes)
    {
        if (map.TileSet is not { } set)
            return;
        _pieces.Clear();
        var size = chunk.Size;
        if (_full.Length < size * size)
            _full = new bool[size * size];
        var full = _full.AsSpan(0, size * size);
        full.Clear();
        var tile = new Vector2(set.TileSize.X, set.TileSize.Y);
        var half = tile * 0.5f;
        var origin = new Vector2(chunk.Origin.X, chunk.Origin.Y);
        for (var i = 0; i < chunk.Cells.Length; i++)
        {
            var cell = chunk.Cells[i];
            if (cell.IsEmpty || set.GetTileData(cell) is not { Collision.Count: > 0 } data)
                continue;
            var centre = (origin + new Vector2(i % size + 0.5f, i / size + 0.5f)) * tile;
            foreach (var polygon in data.Collision)
            {
                if (polygon is null || polygon.PhysicsLayer != layer || polygon.Points.Length < 3)
                    continue;
                if (TilePolygons.IsFullTile(polygon.Points, half) && (!cell.Transpose || tile.X == tile.Y))
                {
                    full[i] = true;
                    continue;
                }

                _points.Clear();
                foreach (var point in polygon.Points)
                    _points.Add(centre + TilePolygons.Transform(point, cell.FlipH, cell.FlipV, cell.Transpose));
                if (!TilePolygons.Decompose(CollectionsMarshal.AsSpan(_points), _pieces))
                    Log.Warning($"[TileMap] {map.Label}: a collision polygon of tile {cell.AtlasCoords} cannot be triangulated; ignored.");
            }
        }

        // Greedy rectangles: a row run of full cells, extended down while the rows below have the same run.
        var toBox = scale / pixelsPerMeter;
        Span<B2Vec2> corners = stackalloc B2Vec2[TilePolygons.MaxVertices];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (!full[y * size + x])
                    continue;
                var width = full.Slice(y * size + x, size - x).IndexOf(false);
                width = width < 0 ? size - x : width;
                var end = y + 1;
                while (end < size && !full.Slice(end * size + x, width).Contains(false))
                    end++;
                for (var row = y; row < end; row++)
                    full.Slice(row * size + x, width).Clear();
                var min = (origin + new Vector2(x, y)) * tile * toBox;
                var max = (origin + new Vector2(x + width, end)) * tile * toBox;
                corners[0] = PhysicsSpace2D.ToB2(min);
                corners[1] = PhysicsSpace2D.ToB2(new Vector2(max.X, min.Y));
                corners[2] = PhysicsSpace2D.ToB2(max);
                corners[3] = PhysicsSpace2D.ToB2(new Vector2(min.X, max.Y));
                Add(corners[..4], shapes);
            }
        }

        foreach (var piece in _pieces)
        {
            var count = Math.Min(piece.Length, TilePolygons.MaxVertices);
            for (var i = 0; i < count; i++)
                corners[i] = PhysicsSpace2D.ToB2(piece[i] * toBox);
            Add(corners[..count], shapes);
        }
    }

    /// <summary>What the shapes of a body have in common.</summary>
    public static B2ShapeDef Definition(uint layer, uint mask, PhysicsMaterial? material)
    {
        var def = b2DefaultShapeDef();
        def.filter = PhysicsSpace2D.PackFilter(layer, mask);
        def.enableCustomFiltering = true;
        def.enableSensorEvents = false;
        def.enableContactEvents = false;
        def.updateBodyMass = false;
        def.material.friction = material?.Friction ?? PhysicsMaterial.DefaultFriction;
        def.material.restitution = material?.Bounce ?? 0f;
        return def;
    }

    private static void Add(ReadOnlySpan<B2Vec2> points, List<ShapeGeometry2D> shapes)
    {
        var hull = b2ComputeHull(points, points.Length);
        if (hull.count >= 3) // not degenerate at this scale
            shapes.Add(new ShapeGeometry2D { Type = B2ShapeType.b2_polygonShape, Polygon = b2MakePolygon(hull, 0f) });
    }
}
