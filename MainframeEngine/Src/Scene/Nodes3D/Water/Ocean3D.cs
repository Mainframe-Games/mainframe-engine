using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// An open sea (G8c.11, ADR 0298): a camera-centred geometry clipmap drawn with a <see cref="WaterMaterial3D"/> whose
/// <see cref="WaterMaterial3D.WaveDisplacement"/> moves it by the waves, and a water body that answers
/// <see cref="World3D.Water"/> queries with the wave height (<see cref="OceanWaves"/>, on <see cref="SceneTree.ShaderTime"/>).
/// </summary>
/// <remarks>
/// <para>The sea level is the node's global Y; its tilt and scale are ignored. Level L of the grid has cells of
/// <see cref="BaseSpacing"/> × 2ᴸ and is a ring of 4 × <see cref="PatchQuads"/> cells a side around the level inside it,
/// each level snapped to twice its spacing around the viewport's active camera. A ring's hole sits at one of four
/// one-cell offsets from its centre (the inner level's snap), so the grid is four ring meshes and one full patch (the
/// first drawn level), each drawn as instances of one <see cref="MultiMesh"/> by internal, unowned
/// <see cref="MultiMeshInstance3D"/> children that are never saved. There are no skirts (the water is blended without
/// depth writes, so a skirt under a coarser level shows through it, #296): a level morphs into the next towards its
/// outer edge, whose odd vertices sit on the coarser grid's and whose waves are filtered at the coarser cell, so the
/// levels meet without a crack or a step. Levels run until the grid reaches
/// <see cref="Extent"/>; levels whose cells are under a quarter of a pixel straight below the camera are skipped.</para>
/// <para>Queries answer within ±<see cref="Extent"/> of the grid's centre: the unfiltered wave height (the render drops
/// waves under a few pixels, a sub-pixel difference), <see cref="FallbackDepth"/> as the column (the ocean knows no bed)
/// and no flow. Where a higher water body overlaps (a lagoon from the terrain's water layer), it wins.</para>
/// <para>One grid per node, following one camera: other cameras in the same world see it centred on that camera.</para>
/// </remarks>
[EditorIcon("ripple", Family = EditorIconFamily.Space3D)]
public class Ocean3D : Node3D, IWaterBody3D
{
    /// <summary>The most levels a grid has.</summary>
    public const int MaxLevels = OceanSurface.MaxLevels;

    private readonly OceanSurface _surface = new();
    private readonly MultiMeshInstance3D?[] _instances = new MultiMeshInstance3D?[OceanSurface.Variants];
    private World3D? _world;

    /// <summary>
    /// The sea's material; null: a shared default with the ocean's settings (waves of 1.5 m Hs displaced, hex-tiled
    /// ripples, macro variation, surf, refraction, no ribbon-edge foam).
    /// </summary>
    [Export]
    public WaterMaterial3D? Material
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            ApplyMaterial();
        }
    }

    /// <summary>Vertex spacing of the finest level, metres.</summary>
    [Export(Range = "0.05,16,0.05")]
    public float BaseSpacing { get; set; } = 0.25f;

    /// <summary>Quads per patch side: a level's ring is 4 × this cells a side (rebuilds the patches).</summary>
    [Export(Range = "4,128,1")]
    public int PatchQuads { get; set; } = 32;

    /// <summary>Half size of the grid, metres: levels are added until a ring reaches it.</summary>
    [Export(Range = "100,100000,100")]
    public float Extent { get; set; } = 20_000f;

    /// <summary>The water column of every vertex (<c>Custom0.x</c>): what the non-refracting look and the queries use.</summary>
    [Export(Range = "0,1000,0.1")]
    public float FallbackDepth { get; set; } = 50f;

    /// <summary>Scales which levels are skipped below the camera (0: none; 2: twice as many pixels per finest cell).</summary>
    [Export(Range = "0,8,0.05")]
    public float LodBias { get; set; } = 1f;

    /// <summary>The ocean's default material, shared by every <see cref="Ocean3D"/> without one.</summary>
    public static WaterMaterial3D DefaultMaterial => OceanSurface.DefaultMaterial;

    /// <summary>The first level drawn this frame (finer ones are skipped), or −1 before the grid's first update.</summary>
    public int FirstDrawnLevel => _surface.FirstLevel;

    /// <summary>Levels in the grid (drawn or skipped).</summary>
    public int LevelCount => _surface.LevelCount;

    /// <summary>The material drawn: <see cref="Material"/> or <see cref="DefaultMaterial"/>.</summary>
    public WaterMaterial3D EffectiveMaterial => Material ?? DefaultMaterial;

    /// <inheritdoc cref="OceanSurface.CreateDefaultMaterial"/>
    public static WaterMaterial3D CreateDefaultMaterial() => OceanSurface.CreateDefaultMaterial();

    /// <inheritdoc />
    public Aabb WaterBounds => Surface.WaterBounds;

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample) => Surface.TrySample(position, out sample);

    /// <summary>The drawn surface's world Y above world XZ <paramref name="xz"/> (sea level when the material does not displace).</summary>
    public float SurfaceHeightAt(Vector2 xz) => Surface.SurfaceHeightAt(xz);

    // The sea as it is now, whoever asks.
    private OceanSurface Surface
    {
        get
        {
            _surface.Material = EffectiveMaterial;
            _surface.Settings = new OceanSettings(BaseSpacing, PatchQuads, Extent, FallbackDepth, LodBias);
            _surface.Place = IsInsideTree ? GlobalTransform : Transform;
            (_surface.Tree, _surface.World) = (Tree, _world);
            return _surface;
        }
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.Water.Register(this);
    }

    protected override void OnReady()
    {
        base.OnReady();
        for (var v = 0; v < OceanSurface.Variants; v++)
        {
            if (_instances[v] is not null)
                continue;
            _instances[v] = new MultiMeshInstance3D
            {
                Name = v == 0 ? "Patch" : $"Ring{v}",
                Multimesh = _surface.Part(v),
            };
            AddChild(_instances[v]!); // unowned: generated, never saved
        }

        ApplyMaterial();
        UpdateGrid();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        UpdateGrid();
    }

    protected override void OnExitTree()
    {
        _world?.Water.Unregister(this);
        _world = null;
        base.OnExitTree();
    }

    private void ApplyMaterial()
    {
        var material = EffectiveMaterial;
        foreach (var instance in _instances)
        {
            if (instance is not null)
                instance.MaterialOverride = material;
        }
    }

    /// <summary>
    /// Moves the grid under the viewport's active camera: snaps each level, picks each ring's variant, skips levels finer
    /// than the pixel and rewrites the instances that changed. Called every process frame; 0 B.
    /// </summary>
    public void UpdateGrid()
    {
        if (!IsInsideTree)
            return;
        var camera = GetViewport()?.ViewCamera;
        Surface.Update(camera?.Eye, camera?.Fov ?? 0f, GetViewport()?.Size.Y ?? 0f);
        for (var v = 0; v < OceanSurface.Variants; v++)
            _instances[v]!.Visible = _surface.IsUsed(v);
    }

    /// <inheritdoc cref="OceanSurface.BuildPatch"/>
    internal static ArrayMesh BuildPatch(int cells, int holeX, int holeZ, float column) => OceanSurface.BuildPatch(cells, holeX, holeZ, column);
}
