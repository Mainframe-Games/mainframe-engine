using System.Numerics;

namespace MainframeEngine;

/// <summary>A filled polygon as a <see cref="CanvasDrawing"/>, as Godot's <c>Polygon2D</c>. After a change, call <see cref="CanvasDrawing.QueueRedraw"/>.</summary>
[EditorIcon("polygon", Family = EditorIconFamily.Resource)]
public sealed class PolygonDrawing : CanvasDrawing
{
    /// <summary>The points (Godot's <c>polygon</c>): the outline, then <see cref="InternalVertexCount"/> internal vertices.</summary>
    [Export] public Vector2[] Polygon { get; set; } = [];

    /// <summary>Texture coordinates in texture pixels, one per point; empty: the points themselves.</summary>
    [Export] public Vector2[] UV { get; set; } = [];

    /// <summary>The fill (multiplied with the texture), used when <see cref="VertexColors"/> does not have one colour per point.</summary>
    [Export] public Color Color { get; set; } = Colors.White;

    /// <summary>A colour per point (Godot's <c>vertex_colors</c>); any other length uses <see cref="Color"/>.</summary>
    [Export] public Color[] VertexColors { get; set; } = [];

    /// <summary>Added to every point (pixels).</summary>
    [Export] public Vector2 Offset { get; set; }

    /// <summary>The picture that fills it; none for plain colours.</summary>
    [Export] public Texture2D? Texture { get; set; }

    /// <summary>Moves the picture (pixels of the texture).</summary>
    [Export] public Vector2 TextureOffset { get; set; }

    /// <summary>Scales the picture: 2 shows it half as large.</summary>
    [Export] public Vector2 TextureScale { get; set; } = Vector2.One;

    /// <summary>Turns the picture (radians).</summary>
    [Export] public float TextureRotation { get; set; }

    /// <summary>Index lists, each a polygon triangulated on its own (Godot's <c>polygons</c>); empty: the outline.</summary>
    [Export] public int[][] Polygons { get; set; } = [];

    /// <summary>How many of the last points are internal: left out of the outline, used by <see cref="Polygons"/> and skinning.</summary>
    [Export(Range = "0,100000,1")] public int InternalVertexCount { get; set; }

    /// <summary>
    /// For each bone of a skeleton a weight per point, for an entity with a <see cref="Ecs.CanvasSkin"/>; the number of a bone is its <see cref="Ecs.CanvasBone.Index"/>. A point
    /// follows its four heaviest bones. An empty list is a bone that moves nothing.
    /// </summary>
    [Export] public float[][] BoneWeights { get; set; } = [];

    /// <summary>As of the last time it was drawn; null without weights.</summary>
    internal PolygonSkin? Skin { get; private set; }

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
