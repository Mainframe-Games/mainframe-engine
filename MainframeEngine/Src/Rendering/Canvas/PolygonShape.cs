using System.Numerics;

namespace MainframeEngine;

/// <summary>The triangles and texture coordinates of a <see cref="Polygon2D"/> and a <see cref="PolygonDrawing"/>, as in Godot's <c>polygon_2d.cpp</c>.</summary>
internal static class PolygonShape
{
    /// <summary>Without polygons those of the outline, which internal points are not in; else of each polygon on its own.</summary>
    public static int[] Triangles(Vector2[] source, int[][] polygons, int internalPoints)
    {
        if (polygons.Length == 0)
        {
            var outline = Math.Max(0, source.Length - internalPoints);
            return outline >= 3 ? CanvasPrimitives.Triangulate(source.AsSpan(0, outline)) ?? [] : [];
        }

        var indices = new List<int>();
        var scratch = new List<Vector2>();
        foreach (var polygon in polygons)
        {
            if (polygon is null || polygon.Length < 3)
                continue;
            scratch.Clear();
            var valid = true;
            foreach (var index in polygon)
            {
                if ((uint)index >= (uint)source.Length)
                {
                    valid = false;
                    break;
                }

                scratch.Add(source[index]);
            }

            if (!valid || CanvasPrimitives.Triangulate(scratch.ToArray()) is not { } local)
                continue;
            foreach (var i in local)
                indices.Add(polygon[i]);
        }

        return [.. indices];
    }

    /// <summary>Transform2D(rotation, offset).scale(scale), then divided by the texture's size.</summary>
    public static void TextureCoordinates(ReadOnlySpan<Vector2> points, Vector2 offset, float rotation, Vector2 scale, Texture2D texture, Span<Vector2> uvs)
    {
        var (sin, cos) = MathF.SinCos(rotation);
        var size = new Vector2(texture.Width, texture.Height);
        for (var i = 0; i < uvs.Length; i++)
        {
            var p = points[i];
            var rotated = new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos) + offset;
            uvs[i] = rotated * scale / size;
        }
    }
}
