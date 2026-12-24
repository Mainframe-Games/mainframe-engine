using System.Numerics;
using Spine;

namespace MainframeEngine;

/// <summary>
/// Writes a skeleton as triangles for the 2D canvas, whose Y goes down: what a <see cref="SpineSprite"/> and a <see cref="Ecs.SpineFigure"/> on the canvas are drawn from.
/// Every slot is blended as usual; Spine's other modes are not supported.
/// </summary>
internal sealed class SpineCanvas : ISpineGeometrySink
{
    private readonly SpineGeometry _geometry = new();
    private Vector2[] _points = new Vector2[256];
    private Vector2[] _uvs = new Vector2[256];
    private Vector4[] _colors = new Vector4[256];
    private CanvasDrawList _list = null!;
    private Func<AtlasPage, Texture2D?> _texture = null!;
    private float _scale;

    /// <summary>Adds the pose of <paramref name="skeleton"/> to <paramref name="list"/>.</summary>
    /// <param name="skeleton">Its world transforms are worked out.</param>
    /// <param name="list">What it is drawn into.</param>
    /// <param name="scale">Pixels per unit of the skeleton.</param>
    /// <param name="texture">The picture of an atlas page.</param>
    public void Build(Skeleton skeleton, CanvasDrawList list, float scale, Func<AtlasPage, Texture2D?> texture)
    {
        (_list, _scale, _texture) = (list, scale, texture);
        _geometry.Build(skeleton, this);
    }

    /// <summary>Where a bone is, in the space the triangles are in.</summary>
    public static Transform2D PlaceOf(Bone bone, float scale)
    {
        // Y-up world matrix M; the Y-down frame spine-godot reports is F·M·F (F = diag(1, −1)), origin F·world.
        var pose = bone.AppliedPose;
        return new Transform2D(new Vector2(pose.A, -pose.C) * scale, new Vector2(-pose.B, pose.D) * scale, new Vector2(pose.WorldX, -pose.WorldY) * scale);
    }

    /// <summary>The picture of an atlas page, with the import settings of its <c>.mfmeta</c> when it is in the project.</summary>
    public static Texture2D LoadPage(string path)
    {
        var project = AssetDatabase.Current.ToProjectPath(path);
        return ResourceLoader.Exists(project) ? ResourceLoader.Load<Texture2D>(project) : Texture2D.FromFile(path);
    }

    void ISpineGeometrySink.Add(in SpineDrawItem item)
    {
        var vertices = item.Vertices;
        var count = vertices.Length / 2;
        if (count > _points.Length)
        {
            var size = Math.Max(count, _points.Length * 2);
            Array.Resize(ref _points, size);
            Array.Resize(ref _uvs, size);
            Array.Resize(ref _colors, size);
        }

        var uvs = item.Uvs;
        for (var i = 0; i < count; i++)
        {
            _points[i] = new Vector2(vertices[i * 2], -vertices[i * 2 + 1]) * _scale;
            _uvs[i] = new Vector2(uvs[i * 2], uvs[i * 2 + 1]);
            _colors[i] = item.Color;
        }

        CanvasPrimitives.Triangles(_list, _points.AsSpan(0, count), item.Triangles, _colors.AsSpan(0, count), _uvs.AsSpan(0, count), _texture(item.Region.page));
    }
}
