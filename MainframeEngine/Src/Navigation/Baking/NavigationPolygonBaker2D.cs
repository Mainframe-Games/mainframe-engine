using System.Numerics;

namespace MainframeEngine;

/// <summary>Makes the mesh of a <see cref="NavigationPolygon"/> with its settings, for <see cref="GroundBaker"/>.</summary>
internal static class NavigationPolygonBaker2D
{
    /// <summary>The mesh of <paramref name="polygon"/>'s outlines without the obstructions.</summary>
    public static (Vector2[] Vertices, int[][] Polygons)? Build(NavigationPolygon polygon, List<Vector2[]> obstructions, out string? error)
    {
        error = null;
        var rect = polygon.BakingRect;
        if (polygon.Outlines.Length == 0 && !(rect.Size.X > 0f && rect.Size.Y > 0f))
        {
            error = "the navigation polygon has no outlines and no baking rectangle";
            return null;
        }

        try
        {
            return NavigationPolygonBuilder.Build(polygon.Outlines, obstructions, polygon.AgentRadius, polygon.CellSize, rect);
        }
        catch (ArgumentOutOfRangeException e)
        {
            error = e.Message;
            return null;
        }
    }
}
