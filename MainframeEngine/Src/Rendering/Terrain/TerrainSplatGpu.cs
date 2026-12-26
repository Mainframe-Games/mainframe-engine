using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// std140 parameters of <c>Terrain/TerrainSplat.vk.frag</c> (432 bytes): per layer (twelve) the tiling, height-blend
/// contrast, normal scale and linear tint; the distance bands, slope thresholds, macro variation and options.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct TerrainSplatParams
{
    public const int Size = 432;

    /// <summary>x = 1 / tiling metres, y = height blend contrast, z = normal scale, w = porosity.</summary>
    public fixed float Layers[TerrainSplatMaterial3D.MaxLayers * 4];

    /// <summary>rgb = linear tint, a = how much of the ground map's colour the layer takes.</summary>
    public fixed float Tints[TerrainSplatMaterial3D.MaxLayers * 4];

    /// <summary>x = detail distance, y = far distance, z = 1 / far tiling scale, w = macro strength.</summary>
    public Vector4 Bands;

    /// <summary>x = cos(triplanar start), y = cos(triplanar end), z = 1 / macro scale, w = layer count.</summary>
    public Vector4 Slope;

    /// <summary>x = hex-tiling on, y = height from the height array's red (1) or the albedo's alpha (0; RGBA8 arrays), z = the highest porosity of a layer.</summary>
    public Vector4 Options;

    /// <summary>Packs <paramref name="m"/> (tints from sRGB to linear); <paramref name="heightArray"/>: the arrays are compressed.</summary>
    public static TerrainSplatParams From(TerrainSplatMaterial3D m, bool heightArray = false)
    {
        var p = new TerrainSplatParams();
        var count = m.LayerCount;
        var most = 0f;
        for (var i = 0; i < TerrainSplatMaterial3D.MaxLayers; i++)
        {
            var layer = i < count ? m.Layers[i] : null;
            var tiling = MathF.Max(layer?.TilingMeters ?? 4f, 1e-3f);
            p.Layers[i * 4] = 1f / tiling;
            p.Layers[i * 4 + 1] = Math.Clamp(layer?.HeightBlendContrast ?? 0.2f, 0f, 1f);
            p.Layers[i * 4 + 2] = layer?.NormalScale ?? 1f;
            p.Layers[i * 4 + 3] = Math.Clamp(layer?.Porosity ?? 0f, 0f, 1f);
            most = MathF.Max(most, p.Layers[i * 4 + 3]);
            var tint = layer?.Tint ?? System.Drawing.Color.White;
            var linear = ColorSpace.SrgbToLinear(new Vector3(tint.R, tint.G, tint.B) / 255f);
            p.Tints[i * 4] = linear.X;
            p.Tints[i * 4 + 1] = linear.Y;
            p.Tints[i * 4 + 2] = linear.Z;
            p.Tints[i * 4 + 3] = Math.Clamp(layer?.ColorMap ?? 1f, 0f, 1f);
        }

        var detail = MathF.Max(m.DetailDistance, 0f);
        var far = MathF.Max(m.FarDistance, detail + 1e-3f);
        p.Bands = new Vector4(detail, far, 1f / MathF.Max(m.FarTilingScale, 1e-3f), Math.Clamp(m.MacroStrength, 0f, 1f));
        var start = Math.Clamp(m.TriplanarStartDegrees, 0f, 90f);
        var end = Math.Clamp(MathF.Max(m.TriplanarEndDegrees, start + 0.01f), 0f, 90.01f);
        p.Slope = new Vector4(MathF.Cos(start * MathF.PI / 180f), MathF.Cos(end * MathF.PI / 180f), 1f / MathF.Max(m.MacroScaleMeters, 1e-3f), count);
        p.Options = new Vector4(m.AntiTiling ? 1f : 0f, heightArray ? 1f : 0f, most, 0f);
        return p;
    }
}

/// <summary>
/// A <see cref="TerrainSplatMaterial3D"/>'s packed layer arrays and parameter UBO: one per material, shared by every
/// terrain that draws it (ADR 0296), reference-counted by their <see cref="TerrainSplatGpu"/>s.
/// </summary>
internal sealed class TerrainSplatArrays
{
    public Texture2DArrayGpu? Albedo;
    public Texture2DArrayGpu? Normal;
    public Texture2DArrayGpu? Orm;

    /// <summary>The BC4 height array (ADR 0301); null for RGBA8 arrays, whose albedo alpha holds the height.</summary>
    public Texture2DArrayGpu? Height;

    /// <summary>Whether the uploaded parameters say the height comes from <see cref="Height"/> (else the albedo's alpha).</summary>
    public bool UploadedHeightArray;

    /// <summary>
    /// The view the shader's height array binds: <see cref="Height"/>'s, else the RGBA8 albedo's (the shader then reads its
    /// alpha, <see cref="TerrainSplatParams.Options"/>.y).
    /// </summary>
    public ImageView HeightView() => Height?.Gpu?.View ?? Albedo!.Gpu!.View;

    /// <summary><see cref="TerrainLayerPacker.ContentStamp"/> of the packed arrays (null: never packed).</summary>
    public int? PackedStamp;

    /// <summary>Bumped on every pack: the terrains' sets rewrite (new arrays restart their generations).</summary>
    public int Packs;

    public GpuBuffer? Params;
    public int UploadedVersion;
    public int RefCount;

    /// <summary>The frame the arrays and parameters were last brought up to date (once per frame, whatever the terrains).</summary>
    public ulong PreparedFrame;

    /// <summary>
    /// Per layer: the finest mip level a visible chunk painted with it asked for in <see cref="LayerRequestFrames"/>
    /// (ADR 0302), over every terrain drawing the material, while the renderer tracks requests.
    /// </summary>
    public readonly int[] LayerRequests = new int[TerrainData.MaxLayers];

    /// <summary>Per layer: the frame of <see cref="LayerRequests"/> (0: never requested).</summary>
    public readonly ulong[] LayerRequestFrames = new ulong[TerrainData.MaxLayers];

    /// <summary>The streamed entry while the arrays stream as one (ADR 0302 phase 3), else null.</summary>
    public StreamedEntry? Streamed;

    /// <summary>The streamer <see cref="Streamed"/> is registered with.</summary>
    public TextureStreamer? Streamer;

    /// <summary>The size the layers were packed at (the request maths use it; 0 before the first pack).</summary>
    public int LayerSize;

    /// <summary>The bytes of the arrays' images.</summary>
    public ulong ResidentBytes() => (Albedo?.Gpu?.Image.Allocation.Size ?? 0) + (Normal?.Gpu?.Image.Allocation.Size ?? 0) +
                                    (Orm?.Gpu?.Image.Allocation.Size ?? 0) + (Height?.Gpu?.Image.Allocation.Size ?? 0);

    /// <summary>The streamer swapped the arrays' images: every terrain drawing them rewrites its set.</summary>
    public void BumpGenerations()
    {
        Albedo?.BumpGeneration();
        Normal?.BumpGeneration();
        Orm?.BumpGeneration();
        Height?.BumpGeneration();
    }

    /// <summary>Takes <paramref name="level"/> as this frame's request of <paramref name="layer"/> when it is finer than the frame's others.</summary>
    public void RequestLayer(int layer, ulong frame, int level)
    {
        if (LayerRequestFrames[layer] != frame || level < LayerRequests[layer])
            LayerRequests[layer] = level;
        LayerRequestFrames[layer] = frame;
    }

    public void Dispose()
    {
        DisposeArrays();
        Params?.Dispose();
        Params = null;
    }

    public void DisposeArrays()
    {
        if (Streamed is { } entry)
            Streamer?.Unregister(entry);
        Streamed = null;
        Albedo?.Dispose();
        Normal?.Dispose();
        Orm?.Dispose();
        Height?.Dispose();
        Albedo = Normal = Orm = Height = null;
    }
}

/// <summary>
/// The GPU state of one terrain drawing a <see cref="TerrainSplatMaterial3D"/>, next to its <see cref="MaterialGpu"/>
/// (which keeps a default set 2 for the object-ID pass): the material's shared <see cref="Arrays"/>, the terrain's
/// weight maps (one array, <see cref="TerrainData.GetSplatArray"/>) and the terrain splat descriptor set
/// (<see cref="MeshRenderer"/>'s second set layout) binding both.
/// </summary>
internal sealed class TerrainSplatGpu(TerrainSplatArrays arrays)
{
    public TerrainSplatArrays Arrays { get; } = arrays;

    /// <summary>The terrain's weight maps (2 or 3 layers); null without a Realistic terrain.</summary>
    public Texture2DArrayGpu? Weights;

    public DescriptorSet Set;
    public DescriptorPool SetPool;

    /// <summary>The buffer at binding 8 (<see cref="MeshRenderer.SurfCells"/>).</summary>
    public GpuBuffer? SurfCells;

    /// <summary>The buffer at binding 9, which has that of binding 10 with it (<see cref="MeshRenderer.SurfRelief"/>).</summary>
    public GpuBuffer? SurfRelief;

    /// <summary>The generations of every image the set was written with (any change rewrites it).</summary>
    public int SetStamp;

    public int CurrentStamp() => HashCode.Combine(Arrays.Packs, Arrays.Albedo?.Generation ?? 0, Arrays.Normal?.Generation ?? 0,
        Arrays.Orm?.Generation ?? 0, Arrays.Height?.Generation ?? 0, Weights?.Generation ?? 0);

    public void DisposeWeights()
    {
        Weights?.Dispose();
        Weights = null;
    }
}
