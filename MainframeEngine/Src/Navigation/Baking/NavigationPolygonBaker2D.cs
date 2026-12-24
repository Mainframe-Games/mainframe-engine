using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// G3.9: bakes a <see cref="NavigationPolygon"/> for a <see cref="NavigationRegion2D"/> from the scene, Godot's way. The
/// traversable area is the polygon's <see cref="NavigationPolygon.Outlines"/> (clipped to, or replaced by, its
/// <see cref="NavigationPolygon.BakingRect"/>); the obstructions are parsed from the nodes the
/// <see cref="NavigationPolygon.SourceGeometryMode"/> names — <see cref="StaticBody2D"/> collision shapes and
/// <see cref="TileMapLayer"/> collision polygons on <see cref="NavigationPolygon.ParsedCollisionMask"/> (static colliders),
/// <see cref="Polygon2D"/>s (mesh instances), and <see cref="NavigationObstacle2D"/>s with
/// <see cref="NavigationObstacle2D.AffectNavigationMesh"/> — all in the region's local space. Then
/// <see cref="NavigationPolygonBuilder"/> offsets by the agent radius and partitions into convex polygons. Reads nodes
/// only (never Box2D), on the main thread; allocates (edit time, level load).
/// </summary>
public static class NavigationPolygonBaker2D
{
    internal static (Vector2[] Vertices, int[][] Polygons)? Bake(NavigationRegion2D region, NavigationPolygon polygon, out string? error)
    {
        var obstructions = new List<Vector2[]>();
        ParseSourceGeometry(region, polygon, obstructions);
        return Build(polygon, obstructions, out error);
    }

    /// <summary>The mesh of <paramref name="polygon"/>'s outlines without the obstructions.</summary>
    internal static (Vector2[] Vertices, int[][] Polygons)? Build(NavigationPolygon polygon, List<Vector2[]> obstructions, out string? error)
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

    /// <summary>Appends the obstruction outlines <paramref name="polygon"/>'s settings parse for <paramref name="region"/> (its local pixels).</summary>
    public static void ParseSourceGeometry(NavigationRegion2D region, NavigationPolygon polygon, List<Vector2[]> obstructions)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(polygon);
        ArgumentNullException.ThrowIfNull(obstructions);
        var toLocal = region.GlobalTransform.AffineInverse();
        var parser = new Parser(polygon, toLocal, obstructions);
        if (polygon.SourceGeometryMode == NavigationSourceGeometryMode.RootNodeChildren || region.Tree is not { } tree)
        {
            foreach (var child in region.Children)
                parser.Parse(child, recurse: true);
            return;
        }

        foreach (var node in tree.GetNodesInGroup(polygon.SourceGeometryGroupName))
            parser.Parse(node, recurse: polygon.SourceGeometryMode == NavigationSourceGeometryMode.GroupsWithChildren);
    }

    private sealed class Parser(NavigationPolygon polygon, Transform2D toLocal, List<Vector2[]> output)
    {
        private readonly bool _colliders = polygon.ParsedGeometryType != NavigationParsedGeometryType.MeshInstances;
        private readonly bool _meshes = polygon.ParsedGeometryType != NavigationParsedGeometryType.StaticColliders;
        private readonly uint _mask = polygon.ParsedCollisionMask;
        private readonly ObstructionOutlines _outlines = new(output);

        public void Parse(Node node, bool recurse)
        {
            switch (node)
            {
                case StaticBody2D body when _colliders && (body.CollisionLayer & _mask) != 0:
                    foreach (var child in body.Children)
                        if (child is CollisionShape2D { Disabled: false, Shape: { } shape } collision)
                            _outlines.AddShape(shape, toLocal * collision.GlobalTransform);
                    break;
                case TileMapLayer layer when _colliders:
                    _outlines.AddTiles(layer.Map, toLocal * layer.GlobalTransform, _mask);
                    break;
                case Polygon2D shape when _meshes:
                    _outlines.AddPolygon(shape.Polygon, shape.Polygons, shape.InternalVertexCount, shape.Offset, toLocal * shape.GlobalTransform);
                    break;
                case NavigationObstacle2D { AffectNavigationMesh: true } obstacle when obstacle.VerticesSpan.Length >= 3:
                    _outlines.Add(obstacle.VerticesSpan, toLocal * obstacle.GlobalTransform);
                    break;
            }

            if (!recurse)
                return;
            foreach (var child in node.Children)
                Parse(child, recurse: true);
        }
    }
}
