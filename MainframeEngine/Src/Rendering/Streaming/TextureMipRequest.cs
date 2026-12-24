using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Texture streaming phase 1 (ADR 0302, docs/rendering/texture-streaming.md): the CPU estimate of the finest mip level a
/// surface needs on screen. Texel density (texels per metre on the surface) against pixel density (pixels per metre at
/// the surface's distance): the requested level is <c>floor(log2(texels / pixels))</c>, clamped to the chain.
/// </summary>
internal static class TextureMipRequest
{
    /// <summary>How far ahead along the camera's motion requests look (seconds of the camera's smoothed speed).</summary>
    public const float LookaheadSeconds = 0.5f;

    /// <summary>A splat layer counts for a chunk when its weight is over this (of 255) in some cell of the chunk.</summary>
    public const int LayerWeightThreshold = 8;

    /// <summary>Levels of this size or smaller are the tail, which phase 2 keeps resident with the scene.</summary>
    public const int TailSize = 256;

    /// <summary>A request older than this many frames (about 2 s at 60 fps) no longer counts as current.</summary>
    public const ulong RecentFrames = 120;

    // log2 of a ratio that is a power of two in exact maths lands just below it in floats (tan 45° is 0.99999994).
    private const float RoundingSlack = 1e-3f;

    /// <summary>Mip levels of a full chain for a <paramref name="width"/> × <paramref name="height"/> image.</summary>
    public static int Levels(int width, int height) => BitOperations.Log2((uint)Math.Max(1, Math.Max(width, height))) + 1;

    /// <summary>The first level of the tail (<see cref="TailSize"/> px or smaller on its longer side).</summary>
    public static int TailLevel(int width, int height)
    {
        var size = Math.Max(1, Math.Max(width, height));
        var level = 0;
        while (size > TailSize)
        {
            size >>= 1;
            level++;
        }

        return level;
    }

    /// <summary>
    /// Metres per UV unit of <paramref name="surface"/> in model space: <c>sqrt(Σ triangle area / Σ UV area)</c> over its
    /// triangles. 0 when it has no UVs or no area (its textures then ask for the coarsest level).
    /// </summary>
    public static float MetresPerUv(MeshSurface surface)
    {
        var positions = surface.Positions;
        var uvs = surface.UVs;
        var indices = surface.Indices;
        if (uvs.Length != positions.Length || indices.Length < 3)
            return 0f;
        double area = 0, uvArea = 0;
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length || (uint)c >= (uint)positions.Length)
                continue;
            area += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).Length();
            var e1 = uvs[b] - uvs[a];
            var e2 = uvs[c] - uvs[a];
            uvArea += MathF.Abs(e1.X * e2.Y - e1.Y * e2.X);
        }

        return area > 0 && uvArea > 0 ? (float)Math.Sqrt(area / uvArea) : 0f;
    }

    /// <summary>
    /// Texels per metre of a <paramref name="size"/>-px texture on a mesh surface: <c>size × uvScale / (metresPerUv ×
    /// nodeScale)</c>. 0 for a surface without UV density.
    /// </summary>
    public static float MeshTexelsPerMetre(int size, float uvScale, float metresPerUv, float nodeScale) =>
        metresPerUv > 0f && nodeScale > 0f ? size * uvScale / (metresPerUv * nodeScale) : 0f;

    /// <summary>
    /// Texels per metre of a terrain layer packed at <paramref name="layerSize"/> px and repeating every
    /// <paramref name="tilingMeters"/>: the far band (a chunk whose nearest point is past the material's far distance)
    /// repeats <paramref name="farTilingScale"/> times wider.
    /// </summary>
    public static float TerrainTexelsPerMetre(int layerSize, float tilingMeters, bool farBand, float farTilingScale)
    {
        var tiling = tilingMeters * (farBand ? MathF.Max(farTilingScale, 1f) : 1f);
        return tiling > 0f ? layerSize / tiling : 0f;
    }

    /// <summary>
    /// Pixels a metre covers at <paramref name="distance"/>: <paramref name="pixelScale"/> (<see cref="LodSelection.PixelScale"/>)
    /// over the distance in perspective, the scale itself in orthographic.
    /// </summary>
    public static float PixelsPerMetre(float pixelScale, bool perspective, float distance) =>
        perspective ? pixelScale / MathF.Max(distance, 1e-4f) : pixelScale;

    /// <summary>
    /// The distance requests use: <paramref name="distance"/> less what the camera covers in <see cref="LookaheadSeconds"/>
    /// at <paramref name="speed"/>, at least <paramref name="near"/>.
    /// </summary>
    public static float LookaheadDistance(float distance, float near, float speed) =>
        MathF.Max(near, distance - Lookahead(speed));

    /// <summary>How much nearer things count at <paramref name="speed"/>.</summary>
    public static float Lookahead(float speed) => MathF.Max(speed, 0f) * LookaheadSeconds;

    /// <summary>
    /// The finest level the GPU samples: <c>floor(log2(texels / pixels))</c> clamped to 0 … <paramref name="levels"/> − 1.
    /// A surface without texel density asks for the coarsest level.
    /// </summary>
    public static int Level(float texelsPerMetre, float pixelsPerMetre, int levels)
    {
        var last = Math.Max(levels, 1) - 1;
        if (!(texelsPerMetre > 0f) || float.IsNaN(pixelsPerMetre))
            return last;
        if (!(pixelsPerMetre > 0f))
            return last;
        var lod = MathF.Log2(texelsPerMetre / pixelsPerMetre) + RoundingSlack;
        return lod <= 0f ? 0 : Math.Min((int)lod, last);
    }

    /// <summary>
    /// The bytes of levels <paramref name="fromLevel"/> and coarser of an image of <paramref name="totalBytes"/> holding
    /// <paramref name="levels"/> levels of <paramref name="width"/> × <paramref name="height"/>: its share of the texels.
    /// Format-agnostic (block-compressed levels round up to 4 × 4; the share ignores that).
    /// </summary>
    public static ulong BytesFrom(ulong totalBytes, int width, int height, int levels, int fromLevel)
    {
        if (fromLevel <= 0 || levels <= 1)
            return totalBytes;
        double all = 0, kept = 0;
        for (var l = 0; l < levels; l++)
        {
            double texels = (double)Math.Max(1, width >> l) * Math.Max(1, height >> l);
            all += texels;
            if (l >= fromLevel)
                kept += texels;
        }

        return (ulong)(totalBytes * (kept / all));
    }
}

/// <summary>The camera's smoothed speed for request lookahead (camera cuts above <see cref="MaxSpeed"/> reset it).</summary>
internal struct CameraSpeedTracker
{
    /// <summary>Faster than this between two frames is a cut (a teleport), not motion.</summary>
    public const float MaxSpeed = 150f;

    /// <summary>Time constant of the exponential smoothing, seconds.</summary>
    public const float Smoothing = 0.2f;

    private Vector3 _position;
    private bool _valid;

    /// <summary>Metres per second, smoothed.</summary>
    public float Speed { get; private set; }

    public void Update(Vector3 position, float deltaSeconds)
    {
        if (_valid && deltaSeconds > 0f)
        {
            var instant = Vector3.Distance(position, _position) / deltaSeconds;
            Speed = instant > MaxSpeed ? 0f : Speed + (instant - Speed) * (1f - MathF.Exp(-deltaSeconds / Smoothing));
        }

        _position = position;
        _valid = true;
    }

    public void Reset()
    {
        _valid = false;
        Speed = 0f;
    }
}
