namespace MainframeEngine;

/// <summary>
/// The Realistic terrain's material (ADR 0156): up to twelve <see cref="TerrainLayer"/>s painted by the terrain's
/// splat weight maps (<see cref="TerrainData.GetSplatTexture"/>: two, and a third for layers 8–11), shaded PBR. Assign it to <see cref="Terrain3D.Material"/>:
/// the chunks read their terrain's weight maps. Several terrains (tiles of a larger world) can share one material: the
/// renderer packs its layer arrays once and gives each terrain its own descriptor set for its weight maps (ADR 0296).
/// </summary>
/// <remarks>
/// <para>The renderer packs the layers' textures into three <see cref="Texture2DArray"/>s of
/// <see cref="LayerTextureSize"/>² (albedo sRGB with the layer's height in alpha, normal and ORM linear; every image
/// resized, full mip chains) and gives the material its own pipeline and descriptor set (the arrays, the weight maps
/// as one array, two samplers and a parameter block). Per fragment it takes the four strongest weights (two in the far band),
/// blends them by height (<see cref="TerrainLayer.HeightBlendContrast"/>), hex-tiles the near band
/// (<see cref="AntiTiling"/>), projects triplanar on slopes between <see cref="TriplanarStartDegrees"/> and
/// <see cref="TriplanarEndDegrees"/>, samples at <see cref="FarTilingScale"/> × the tiling past
/// <see cref="DetailDistance"/> (fully past <see cref="FarDistance"/>), tints by a low-frequency noise
/// (<see cref="MacroStrength"/>), blends the layers' normals (whiteout on triplanar projections) and lights the result
/// through <c>shadeLightsPbr</c> and the fog.</para>
/// <para>Without a terrain (another mesh, or a Faceted terrain) layer 0 covers everything. Opaque; shadow casters and
/// the object-ID pass draw like any opaque surface.</para>
/// </remarks>
[EditorIcon("mountain")]
public sealed class TerrainSplatMaterial3D : Material
{
    /// <summary>Layers per material: three RGBA8 weight maps (layers 0–3, 4–7 and 8–11; <see cref="TerrainData.MaxLayers"/>).</summary>
    public const int MaxLayers = TerrainData.MaxLayers;

    private TerrainLayer[] _layers = [];

    /// <summary>The layers, in splat-channel order (at most <see cref="MaxLayers"/>; extra layers are ignored).</summary>
    [Export]
    public TerrainLayer[] Layers
    {
        get => _layers;
        set
        {
            value ??= [];
            if (ReferenceEquals(_layers, value))
                return;
            foreach (var layer in _layers)
                if (layer is not null)
                    layer.Changed -= OnLayerChanged;
            _layers = value;
            foreach (var layer in _layers)
                if (layer is not null)
                    layer.Changed += OnLayerChanged;
            Touch();
        }
    }

    /// <summary>
    /// Width and height (pixels) of every packed layer image; textures of other sizes are resampled. Above 4096 (up to
    /// 8192) the arrays need texture streaming (<c>rendering.textureStreaming</c>, block-compressed layers; ADR 0302): they
    /// stream at this size, within the device's image limit, and otherwise load whole at 4096.
    /// </summary>
    [ExportGroup("Textures")]
    [Export(Range = "64,8192,1")]
    public int LayerTextureSize { get; set => Set(ref field, Math.Clamp(value, 4, 8192)); } = 1024;

    /// <summary>Slope (degrees from flat) where triplanar projection starts to fade in.</summary>
    [ExportGroup("Projection")]
    [Export(Range = "0,90,0.5")]
    public float TriplanarStartDegrees { get; set => Set(ref field, value); } = 35f;

    /// <summary>Slope (degrees) from which the layers are fully triplanar.</summary>
    [Export(Range = "0,90,0.5")]
    public float TriplanarEndDegrees { get; set => Set(ref field, value); } = 45f;

    /// <summary>Hex-tiling (Mikkelsen 2022) in the near band: breaks visible repeats at the cost of three samples per lookup.</summary>
    [Export]
    public bool AntiTiling { get; set => Set(ref field, value); } = true;

    /// <summary>Distance (metres) where the far band starts to blend in.</summary>
    [ExportGroup("Distance")]
    [Export(Range = "0,2000,1")]
    public float DetailDistance { get; set => Set(ref field, value); } = 60f;

    /// <summary>Distance (metres) from which only the far band is drawn (two layers, planar, no hex-tiling).</summary>
    [Export(Range = "0,4000,1")]
    public float FarDistance { get; set => Set(ref field, value); } = 150f;

    /// <summary>The far band's tiling: this many times the layer's <see cref="TerrainLayer.TilingMeters"/>.</summary>
    [Export(Range = "1,16,0.1")]
    public float FarTilingScale { get; set => Set(ref field, value); } = 4f;

    /// <summary>Strength of the low-frequency brightness and hue variation (0 = off).</summary>
    [ExportGroup("Macro variation")]
    [Export(Range = "0,1,0.01")]
    public float MacroStrength { get; set => Set(ref field, value); } = 0.15f;

    /// <summary>Size (metres) of the macro variation's largest features.</summary>
    [Export(Range = "1,1000,1")]
    public float MacroScaleMeters { get; set => Set(ref field, value); } = 48f;

    /// <summary>
    /// The terrain the material was last assigned to (<see cref="Terrain3D.Material"/>); runtime only, not saved. Terrain
    /// chunks draw with their own terrain's splat maps whatever this is (ADR 0296); another mesh drawing the material reads
    /// this terrain's maps.
    /// </summary>
    public Terrain3D? Terrain
    {
        get;
        internal set
        {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            Touch();
        }
    }

    /// <summary>The data whose maps the material reads where it is not on a chunk of a terrain: that of the last ground it was given to.</summary>
    internal TerrainData? Ground
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            Touch();
        }
    }

    /// <summary>The layers the renderer draws: <see cref="Layers"/> up to <see cref="MaxLayers"/> (null entries count as empty layers).</summary>
    public int LayerCount => Math.Min(_layers.Length, MaxLayers);

    public override MaterialRenderState RenderState => new(AlphaMode.Opaque, CullMode.Back, false);

    private void OnLayerChanged() => Touch();

    private void Set<T>(ref T storage, T value)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
            return;
        storage = value;
        Touch();
    }
}
