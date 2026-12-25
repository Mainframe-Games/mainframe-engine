using System.Numerics;

namespace MainframeEngine;

/// <summary>A filled polygon as a <see cref="CanvasDrawing"/>: what a <see cref="Polygon2D"/> is for a node. After a change, call <see cref="CanvasDrawing.QueueRedraw"/>.</summary>
[EditorIcon("polygon", Family = EditorIconFamily.Resource)]
public sealed class PolygonDrawing : CanvasDrawing
{
    /// <inheritdoc cref="Polygon2D.Polygon"/>
    [Export] public Vector2[] Polygon { get; set; } = [];

    /// <inheritdoc cref="Polygon2D.UV"/>
    [Export] public Vector2[] UV { get; set; } = [];

    /// <inheritdoc cref="Polygon2D.Color"/>
    [Export] public Color Color { get; set; } = Colors.White;

    /// <inheritdoc cref="Polygon2D.VertexColors"/>
    [Export] public Color[] VertexColors { get; set; } = [];

    /// <inheritdoc cref="Polygon2D.Offset"/>
    [Export] public Vector2 Offset { get; set; }

    /// <inheritdoc cref="Polygon2D.Texture"/>
    [Export] public Texture2D? Texture { get; set; }

    /// <inheritdoc cref="Polygon2D.TextureOffset"/>
    [Export] public Vector2 TextureOffset { get; set; }

    /// <inheritdoc cref="Polygon2D.TextureScale"/>
    [Export] public Vector2 TextureScale { get; set; } = Vector2.One;

    /// <inheritdoc cref="Polygon2D.TextureRotation"/>
    [Export] public float TextureRotation { get; set; }

    /// <inheritdoc cref="Polygon2D.Polygons"/>
    [Export] public int[][] Polygons { get; set; } = [];

    /// <inheritdoc cref="Polygon2D.InternalVertexCount"/>
    [Export(Range = "0,100000,1")] public int InternalVertexCount { get; set; }

    /// <summary>
    /// For each bone of a skeleton a weight per point, for an entity with a <see cref="Ecs.CanvasSkin"/>; the number of a bone is its <see cref="Ecs.CanvasBone.Index"/>. A point
    /// follows its four heaviest bones. An empty list is a bone that moves nothing.
    /// </summary>
    [Export] public float[][] BoneWeights { get; set; } = [];

    /// <summary>As of the last time it was drawn; null without weights.</summary>
    internal PolygonSkin? Skin { get; private set; }

    /// <summary>The polygon of a node, as it is without its skeleton.</summary>
    /// <param name="node">The node.</param>
    public static PolygonDrawing From(Polygon2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new PolygonDrawing
        {
            Polygon = node.Polygon,
            UV = node.UV,
            Color = node.Color,
            VertexColors = node.VertexColors,
            Offset = node.Offset,
            Texture = node.Texture,
            TextureOffset = node.TextureOffset,
            TextureScale = node.TextureScale,
            TextureRotation = node.TextureRotation,
            Polygons = node.Polygons,
            InternalVertexCount = node.InternalVertexCount,
        };
    }

    /// <inheritdoc/>
    protected override void OnDraw()
    {
        Skin = BoneWeights.Length > 0 ? new PolygonSkin(Polygon.Length, BoneWeights) : null;
        var indices = Polygon.Length < 3 ? [] : PolygonShape.Triangles(Polygon, Polygons, InternalVertexCount);
        if (indices.Length == 0)
            return;
        var points = new Vector2[Polygon.Length];
        for (var i = 0; i < points.Length; i++)
            points[i] = Polygon[i] + Offset;
        Vector2[] uvs = [];
        if (Texture is { Width: > 0, Height: > 0 } texture)
        {
            uvs = new Vector2[points.Length];
            PolygonShape.TextureCoordinates(UV.Length == points.Length ? UV : points, TextureOffset, TextureRotation, TextureScale, texture, uvs);
        }

        Vector4[] colors = VertexColors.Length == points.Length ? [.. VertexColors.Select(static color => (Vector4)color)] : [Color];
        DrawTriangles(points, indices, colors, uvs, Texture);
    }
}
