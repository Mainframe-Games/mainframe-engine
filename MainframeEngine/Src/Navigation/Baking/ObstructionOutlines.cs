using System.Numerics;

namespace MainframeEngine;

/// <summary>What stands in the way in 2D, as outlines: what the bakers make of shapes, tiles and drawn polygons, of nodes and of entities.</summary>
/// <param name="output">Gets an outline for each.</param>
internal sealed class ObstructionOutlines(List<Vector2[]> output)
{
    private const int CircleSegments = 24;

    private readonly List<Vector2I> _cells = [];

    public void Add(ReadOnlySpan<Vector2> points, in Transform2D transform)
    {
        var outline = new Vector2[points.Length];
        for (var i = 0; i < points.Length; i++)
            outline[i] = transform.TransformPoint(points[i]);
        output.Add(outline);
    }

    public void AddShape(Shape2D shape, in Transform2D transform)
    {
        switch (shape)
        {
            case RectangleShape2D rectangle:
                {
                    var h = rectangle.Size * 0.5f;
                    Add([new(-h.X, -h.Y), new(h.X, -h.Y), new(h.X, h.Y), new(-h.X, h.Y)], transform);
                    break;
                }
            case CircleShape2D circle:
                {
                    Span<Vector2> points = stackalloc Vector2[CircleSegments];
                    for (var i = 0; i < CircleSegments; i++)
                    {
                        var angle = i * (2.0 * Math.PI / CircleSegments);
                        points[i] = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * circle.Radius;
                    }

                    Add(points, transform);
                    break;
                }
            case CapsuleShape2D capsule:
                {
                    // Vertical, like Godot's: two half circles joined by straight sides; Height is the whole length.
                    const int half = CircleSegments / 2;
                    Span<Vector2> points = stackalloc Vector2[half * 2 + 2];
                    var r = capsule.Radius;
                    var offset = MathF.Max(0f, capsule.Height * 0.5f - r);
                    var n = 0;
                    for (var i = 0; i <= half; i++)
                    {
                        var angle = i * (Math.PI / half);
                        points[n++] = new Vector2((float)Math.Cos(angle) * r, (float)Math.Sin(angle) * r + offset);
                    }

                    for (var i = 0; i <= half; i++)
                    {
                        var angle = Math.PI + i * (Math.PI / half);
                        points[n++] = new Vector2((float)Math.Cos(angle) * r, (float)Math.Sin(angle) * r - offset);
                    }

                    Add(points[..n], transform);
                    break;
                }
            case CompoundShape2D compound:
                for (var i = 0; i < compound.Shapes.Length; i++)
                    AddShape(compound.Shapes[i], transform * compound.PlaceOf(i));
                break;
            case ConvexPolygonShape2D convex when convex.Points.Length >= 3:
                Add(convex.Points, transform);
                break;
            case ConcavePolygonShape2D concave when concave.Segments.Length >= 6:
                {
                    // Segment pairs round one closed outline (Godot's reading): every segment's first point.
                    var segments = concave.Segments;
                    var points = new Vector2[segments.Length / 2];
                    for (var i = 0; i < points.Length; i++)
                        points[i] = segments[i * 2];
                    Add(points, transform);
                    break;
                }
        }
    }

    /// <summary>The collision polygons of a map's tiles on <paramref name="mask"/>.</summary>
    public void AddTiles(TileMap map, in Transform2D transform, uint mask)
    {
        if (map.TileSet is not { } set)
            return;
        Span<Vector2> points = stackalloc Vector2[TilePolygons.MaxVertices * 4];
        _cells.Clear();
        map.GetUsedCells(_cells);
        foreach (var coords in _cells)
        {
            var cell = map.GetCell(coords);
            if (cell.IsEmpty || set.GetTileData(cell) is not { Collision.Count: > 0 } data)
                continue;
            var centre = map.MapToLocal(coords);
            foreach (var collision in data.Collision)
            {
                if (collision is null || collision.Points.Length < 3)
                    continue;
                var physics = collision.PhysicsLayer;
                var bits = physics >= 0 && physics < set.PhysicsLayers.Count && set.PhysicsLayers[physics] is { } info
                    ? info.CollisionLayer
                    : CollisionLayers.Default;
                if ((bits & mask) == 0)
                    continue;
                var source = collision.Points;
                var span = source.Length <= points.Length ? points[..source.Length] : new Vector2[source.Length];
                for (var i = 0; i < source.Length; i++)
                    span[i] = centre + TilePolygons.Transform(source[i], cell.FlipH, cell.FlipV, cell.Transpose);
                Add(span, transform);
            }
        }
    }

    /// <summary>What a <see cref="Polygon2D"/> or a <see cref="PolygonDrawing"/> draws.</summary>
    public void AddPolygon(ReadOnlySpan<Vector2> points, int[][]? polygons, int inner, Vector2 offset, in Transform2D transform)
    {
        if (points.Length < 3)
            return;
        if (polygons is { Length: > 0 })
        {
            foreach (var indices in polygons)
            {
                if (indices is not { Length: >= 3 })
                    continue;
                var outline = new Vector2[indices.Length];
                var valid = true;
                for (var i = 0; i < indices.Length && valid; i++)
                {
                    valid = (uint)indices[i] < (uint)points.Length;
                    if (valid)
                        outline[i] = points[indices[i]] + offset;
                }

                if (valid)
                    Add(outline, transform);
            }

            return;
        }

        var count = points.Length - Math.Clamp(inner, 0, points.Length);
        if (count < 3)
            return;
        var ring = new Vector2[count];
        for (var i = 0; i < count; i++)
            ring[i] = points[i] + offset;
        Add(ring, transform);
    }
}
