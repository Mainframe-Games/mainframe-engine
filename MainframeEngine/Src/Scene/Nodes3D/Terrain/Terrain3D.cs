using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A square heightmap terrain (G8a, modelled on TerraBrush): <see cref="Data"/> holds the knobs and layers; the node
/// builds chunk meshes and collision from them and answers exact queries. Terrain-local X and Z run from 0 to
/// <see cref="TerrainData.SizeMeters"/> from the node's <see cref="Node3D.GlobalPosition"/> (the map corner); rotation
/// and scale are not supported.
/// </summary>
/// <remarks>
/// <para>Chunks are internal, unsaved <see cref="TerrainChunk3D"/> children (one per LOD level) and one
/// <see cref="StaticBody3D"/> per chunk with a <see cref="ConcavePolygonShape3D"/> whose faces are exactly the chunk's
/// LOD 0 triangles. The Realistic profile geomipmaps: up to four levels per chunk (every 1st, 2nd, 4th, 8th vertex), each
/// with a skirt hanging below its edges by the coarsest level's error plus one quad, so neighbours at any levels show
/// no cracks; <c>OnProcess</c> shows, per chunk, the coarsest level whose height error projects to at most one pixel
/// (a 1080p view at 60°, scaled by <see cref="LodBias"/>). Collision and queries stay at full resolution.</para>
/// <para>Every edit (through these methods or the <see cref="TerrainData"/>) rebuilds only the touched chunks' meshes
/// and collision and raises <see cref="Changed"/>. Queries are main-thread, allocation-free and clamp to the map.</para>
/// </remarks>
[Tool]
public sealed partial class Terrain3D : Node3D, ISceneSaveHook, IWaterBody3D, ITerrainHost
{
    /// <inheritdoc cref="TerrainGround.WaterSurface"/>
    public const int WaterSurface = TerrainGround.WaterSurface;

    /// <inheritdoc cref="TerrainGround.MaxLodLevels"/>
    public const int MaxLodLevels = TerrainGround.MaxLodLevels;

    /// <inheritdoc cref="TerrainGround.LodPixelsPerRadian"/>
    public const float LodPixelsPerRadian = TerrainGround.LodPixelsPerRadian;

    /// <summary>The material chunks draw with when <see cref="Material"/> is null: matte grey.</summary>
    public static StandardMaterial3D DefaultMaterial => TerrainGround.DefaultMaterial;

    private readonly Action<TerrainChange> _onChanged;
    private TerrainGround? _ground;
    private bool _built;
    private TerrainChunk3D[] _lodNodes = [];      // chunk · levels + level
    private StaticBody3D?[] _bodies = [];
    private MeshInstance3D?[] _waterNodes = [];   // per chunk, null when dry
    private World3D? _world;
    private TerrainFoliage3D? _foliage;

    public Terrain3D() => _onChanged = change => Changed?.Invoke(change);

    /// <summary>What the terrain is made of and answers with; null without <see cref="Data"/>.</summary>
    public TerrainGround? Ground
    {
        get
        {
            _ground?.Position = GlobalPosition;
            return _ground;
        }
    }

    private TerrainGround RequireGround() => Ground ?? throw new InvalidOperationException("The terrain has no data.");

    /// <summary>The terrain's settings and layers. Replacing it tears the chunks down and rebuilds them.</summary>
    [Export]
    public TerrainData? Data
    {
        get => _ground?.Data;
        set
        {
            if (ReferenceEquals(Data, value))
                return;
            FreeChunks();
            if (_ground is { } old)
            {
                UnsubscribeObjects(old.Data);
                old.Changed -= _onChanged;
                _world?.RemoveGround(old);
                old.Release();
            }

            _ground = null;
            if (value is null)
                return;
            _ground = new TerrainGround(value)
            {
                Material = Material,
                WaterMaterial = WaterMaterial,
                LodBias = LodBias,
                FoliageDensityScale = FoliageDensityScale,
                FoliageDistanceScale = FoliageDistanceScale,
                MacroTextureResolution = MacroTextureResolution,
                MacroTextureEnabled = MacroTextureEnabled,
            };
            _ground.Changed += _onChanged;
            _world?.AddGround(_ground);
            for (var edge = 0; edge < 4; edge++)
                _ground.SetNeighbor(edge, _neighbors[edge]?._ground);
            if (IsInsideTree && IsNodeReady)
                Build();
        }
    }

    /// <summary>
    /// What the chunks draw with (any material; null: <see cref="DefaultMaterial"/>). A <see cref="TerrainSplatMaterial3D"/>
    /// draws with this terrain's splat maps and is linked to it (<see cref="TerrainSplatMaterial3D.Terrain"/>); tiles of a
    /// larger world can share one (ADR 0296).
    /// </summary>
    [Export]
    public Material? Material
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            if (field is TerrainSplatMaterial3D old && ReferenceEquals(old.Terrain, this))
                old.Terrain = null;
            if (field is TerrainMaterial3D oldFaceted && ReferenceEquals(oldFaceted.Terrain, this))
                oldFaceted.Terrain = null;
            field = value;
            if (value is TerrainSplatMaterial3D splat)
                splat.Terrain = this;
            if (value is TerrainMaterial3D faceted)
                faceted.Terrain = this;
            _ground?.Material = value;
            foreach (var node in _lodNodes)
                node.RenderStamp++;
        }
    }

    /// <inheritdoc cref="TerrainGround.RenderMaterial"/>
    public Material RenderMaterial
    {
        get
        {
            var material = _ground?.RenderMaterial ?? Material ?? DefaultMaterial;
            if (Material is null && material is TerrainMaterial3D { Terrain: null } own)
                own.Terrain = this;
            return material;
        }
    }

    // ── Neighbours (ADR 0296) ──────────────────────────────────────────────────

    private readonly Terrain3D?[] _neighbors = new Terrain3D?[4]; // by edge: 0 = −Z, 1 = +Z, 2 = −X, 3 = +X (FillLevel's order)

    /// <summary>
    /// The tile past this terrain's −X edge (x = 0), for worlds of several terrains (ADR 0296). Neighbours are mutual:
    /// setting one also sets the other's opposite side (and unlinks a previous one). A neighbour's border chunks hang
    /// their LOD skirts (cracks between levels across the edge stay hidden) and shade the edge vertices with normals across
    /// it, read from the neighbour's heights when its data has the same vertex count and spacing. The tiles are placed
    /// edge to edge by their positions and share the edge row of heights. Runtime only, not saved.
    /// </summary>
    public Terrain3D? NeighborNegativeX { get => _neighbors[2]; set => SetNeighbor(2, value); }

    /// <summary>The tile past the +X edge (x = <see cref="TerrainData.SizeMeters"/>); see <see cref="NeighborNegativeX"/>.</summary>
    public Terrain3D? NeighborPositiveX { get => _neighbors[3]; set => SetNeighbor(3, value); }

    /// <summary>The tile past the −Z edge (z = 0); see <see cref="NeighborNegativeX"/>.</summary>
    public Terrain3D? NeighborNegativeZ { get => _neighbors[0]; set => SetNeighbor(0, value); }

    /// <summary>The tile past the +Z edge (z = <see cref="TerrainData.SizeMeters"/>); see <see cref="NeighborNegativeX"/>.</summary>
    public Terrain3D? NeighborPositiveZ { get => _neighbors[1]; set => SetNeighbor(1, value); }

    private void SetNeighbor(int edge, Terrain3D? value)
    {
        if (ReferenceEquals(_neighbors[edge], value))
            return;
        if (ReferenceEquals(value, this))
            throw new ArgumentException("A terrain cannot be its own neighbour.", nameof(value));
        var old = _neighbors[edge];
        _neighbors[edge] = value;
        var opposite = edge ^ 1;
        if (old is not null && ReferenceEquals(old._neighbors[opposite], this))
            old.SetNeighbor(opposite, null);
        value?.SetNeighbor(opposite, this);
        _ground?.SetNeighbor(edge, value?._ground);
    }

    /// <summary>
    /// What the pond and lake surfaces (from the water layer) draw with: null is <see cref="DefaultWaterMaterial"/>.
    /// </summary>
    [Export]
    public Material? WaterMaterial
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            _ground?.WaterMaterial = value;
            foreach (var node in _waterNodes)
                if (node is not null)
                    node.MaterialOverride = value ?? DefaultWaterMaterial;
        }
    }

    /// <summary>The pond material when <see cref="WaterMaterial"/> is null: a default <see cref="WaterMaterial3D"/>.</summary>
    public static WaterMaterial3D DefaultWaterMaterial => TerrainGround.DefaultWaterMaterial;

    /// <summary>
    /// Bake the terrain's <see cref="MacroTexture"/> (ADR 0175, RVT-lite): its surface from above in a two-layer array the
    /// world's surfaces with <see cref="StandardMaterial3D.TerrainBlend"/> blend towards near the ground. Baked on a worker
    /// thread when the terrain is built (available a few frames later, about a second at 2048² over eight layers) and again
    /// half a second after the last edit; off by default.
    /// </summary>
    [ExportGroup("Macro texture")]
    [Export]
    public bool MacroTextureEnabled
    {
        get;
        set
        {
            field = value;
            _ground?.MacroTextureEnabled = value;
        }
    }

    /// <summary>Texels per side of <see cref="MacroTexture"/> (2048: 12.5 cm over 256 m).</summary>
    [Export(Range = "64,4096,1")]
    public int MacroTextureResolution
    {
        get;
        set
        {
            field = Math.Clamp(value, 64, 4096);
            _ground?.MacroTextureResolution = field;
        }
    } = TerrainMacroTexture.DefaultResolution;

    /// <summary>The baked macro texture (ADR 0175), or null (<see cref="MacroTextureEnabled"/> off, or not built yet).</summary>
    public TerrainMacroTexture? MacroTexture => _ground?.MacroTexture;

    /// <summary>Bakes <see cref="MacroTexture"/> now from the data and material (needs a built terrain); returns it.</summary>
    public TerrainMacroTexture? RebakeMacroTexture() => _ground?.RebakeMacroTexture();

    /// <summary>True while the build's macro bake runs on its worker thread.</summary>
    public bool IsBakingMacroTexture => _ground is { IsBakingMacroTexture: true };

    /// <summary>Realistic chunk LOD: above 1 keeps finer levels further away, below 1 drops them sooner.</summary>
    [Export(Range = "0.25,4,0.05")]
    public float LodBias
    {
        get;
        set
        {
            field = value;
            _ground?.LodBias = value;
        }
    } = 1f;

    /// <summary>
    /// A runtime quality knob (a settings menu's "ground cover density"): the share of each foliage tile's instances that
    /// draw, 0–1 (default 1). The instances are sorted by a uniform hash, so a lower value thins every tile evenly; nothing
    /// is rebuilt or uploaded. Not saved.
    /// </summary>
    public float FoliageDensityScale
    {
        get;
        set
        {
            field = Math.Clamp(value, 0f, 1f);
            _ground?.FoliageDensityScale = field;
        }
    } = 1f;

    /// <summary>
    /// A runtime quality knob (a settings menu's "ground cover distance"): scales every foliage type's
    /// <see cref="FoliageType.CullDistance"/> and <see cref="FoliageType.ThinBand"/>, 0.1–2 (default 1). Nothing is rebuilt. Not
    /// saved.
    /// </summary>
    public float FoliageDistanceScale
    {
        get;
        set
        {
            field = Math.Clamp(value, 0.1f, 2f);
            _ground?.FoliageDistanceScale = field;
        }
    } = 1f;

    /// <summary>Records edits for undo (<see cref="TerrainEdit.Begin"/> / <see cref="TerrainEdit.End"/>).</summary>
    public TerrainEdit Edit => RequireGround().Edit;

    /// <summary>Raised synchronously after every edit with what changed.</summary>
    public event Action<TerrainChange>? Changed;

    /// <summary>LOD levels per chunk (1 for Faceted; 0 before the chunks are built).</summary>
    public int LodLevels => _built ? _ground!.LodLevels : 0;

    /// <summary>Chunks per side (0 before they are built).</summary>
    public int ChunksPerSide => _built ? _ground!.ChunksPerSide : 0;

    /// <inheritdoc cref="TerrainGround.GetChunkLod"/>
    public int GetChunkLod(int cx, int cz) => _ground!.GetChunkLod(cx, cz);

    /// <summary>The node drawing level <paramref name="lod"/> of chunk (<paramref name="cx"/>, <paramref name="cz"/>).</summary>
    public TerrainChunk3D GetChunkNode(int cx, int cz, int lod) => _lodNodes[(cz * ChunksPerSide + cx) * LodLevels + lod];

    /// <inheritdoc cref="TerrainGround.GetChunkLodError"/>
    public float GetChunkLodError(int cx, int cz, int lod) => _ground!.GetChunkLodError(cx, cz, lod);

    /// <inheritdoc cref="TerrainGround.GetChunkShape"/>
    public ConcavePolygonShape3D? GetChunkShape(int cx, int cz) => _ground?.GetChunkShape(cx, cz);

    /// <summary>The node drawing <see cref="TerrainData.FoliageTypes"/> (null before the chunks are built).</summary>
    public TerrainFoliage3D? Foliage => _foliage;

    /// <summary>The collision body of chunk (<paramref name="cx"/>, <paramref name="cz"/>), or null without collision.</summary>
    public StaticBody3D? GetChunkBody(int cx, int cz) => _bodies.Length == 0 ? null : _bodies[cz * ChunksPerSide + cx];

    /// <summary>The water surface of chunk (<paramref name="cx"/>, <paramref name="cz"/>) (ponds, lakes), or null where it is dry.</summary>
    public MeshInstance3D? GetChunkWater(int cx, int cz) => _waterNodes.Length == 0 ? null : _waterNodes[cz * ChunksPerSide + cx];

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.Water.Register(this);
        _world?.AddTerrain(this);
        if (Ground is not { } ground)
            return;
        _world?.AddGround(ground);
        if (!_built)
            return;
        ground.Attach(this);
        SubscribeObjects(ground.Data);
        SyncObjects();
    }

    protected override void OnReady()
    {
        base.OnReady();
        if (!_built && _ground is not null)
            Build();
    }

    /// <summary>
    /// Builds the chunks (meshes, collision, water) and the foliage tiles now instead of when the terrain is ready: on a
    /// loading thread while the terrain is still outside the tree (<see cref="ISceneLoadable.LoadInBackground"/>,
    /// ADR 0183), so entering the tree only creates their GPU resources and bodies. No-op when built or without data.
    /// </summary>
    public void BuildNow()
    {
        if (_built || _ground is not { } ground)
            return;
        Build();
        ground.Foliage.Sync();
    }

    protected override void OnExitTree()
    {
        _world?.Water.Unregister(this);
        _world?.RemoveTerrain(this);
        if (_ground is { } ground)
        {
            _world?.RemoveGround(ground);
            ground.Detach();
            UnsubscribeObjects(ground.Data);
        }

        _world = null;
        base.OnExitTree();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (Ground is not { } ground)
            return;
        ground.Shown = IsVisibleInTree();
        if (_built)
            SyncObjects();
        ground.Process(gameTime.DeltaTime);
        if (!_built || ground.LodLevels <= 1 || GetViewport() is not { } viewport)
            return;
        if (viewport.CameraOverride is { } overrideCamera)
            ground.UpdateLods(overrideCamera.Position - GlobalPosition);
        else if (viewport.ViewCamera is { } active)
            ground.UpdateLods(active.Eye - GlobalPosition);
    }

    internal void UpdateLods(Vector3 localCamera) => _ground!.UpdateLods(localCamera);

    // ── The nodes of the chunks ────────────────────────────────────────────────

    private void Build()
    {
        var ground = Ground!;
        ground.Name = Name;
        ground.Build();
        var data = ground.Data;
        var levels = ground.LodLevels;
        var chunks = ground.ChunksPerSide;
        _lodNodes = new TerrainChunk3D[ground.ChunkCount * levels];
        _bodies = ground.GetChunkShape(0, 0) is null ? [] : new StaticBody3D?[ground.ChunkCount];
        for (var c = 0; c < ground.ChunkCount; c++)
        {
            var (cx, cz) = (c % chunks, c / chunks);
            for (var level = 0; level < levels; level++)
            {
                var node = new TerrainChunk3D
                {
                    Name = string.Create(CultureInfo.InvariantCulture, $"Chunk{cx}_{cz}_Lod{level}"),
                    Terrain = this,
                    ChunkX = cx,
                    ChunkZ = cz,
                    Lod = level,
                    Mesh = ground.MeshOf(c, level),
                    Position = ground.ChunkOrigin(c),
                    CastShadows = data.CastShadows,
                    Visible = level == ground.GetChunkLod(cx, cz),
                };
                _lodNodes[c * levels + level] = node;
                AddChild(node);
            }

            if (ground.ShapeOf(c) is not { } shape)
                continue;
            var body = new StaticBody3D
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"Collision{cx}_{cz}"),
                Position = ground.ChunkOrigin(c),
                CollisionLayer = data.CollisionLayer,
                CollisionMask = data.CollisionMask,
            };
            // Hidden: Visible Collision Shapes skips it (the trimesh is the drawn triangles, and its wireframe would cover
            // the ground and the editor's brush). Visibility does not affect collision.
            body.AddChild(new CollisionShape3D { Name = "Shape", Shape = shape, Visible = false });
            _bodies[c] = body;
            AddChild(body);
        }

        _waterNodes = new MeshInstance3D?[ground.ChunkCount];
        for (var c = 0; c < ground.ChunkCount; c++)
            ShowWater(c);
        _built = true;
        if (IsInsideTree)
        {
            ground.Attach(this);
            SubscribeObjects(data);
        }

        _foliage = new TerrainFoliage3D { Name = "Foliage", Terrain = this };
        ground.Foliage.ShowIn(_foliage);
        AddChild(_foliage);
        SpawnObjects();
    }

    private void FreeChunks()
    {
        if (!_built)
            return;
        foreach (var node in _lodNodes)
            node.Free();
        foreach (var body in _bodies)
            body?.Free();
        foreach (var water in _waterNodes)
            water?.Free();
        _ground!.Foliage.Clear();
        _foliage?.Free();
        _foliage = null;
        FreeObjects();
        _lodNodes = [];
        _bodies = [];
        _waterNodes = [];
        _built = false;
    }

    void ITerrainHost.OnLevel(int chunk, int from, int to)
    {
        var levels = _ground!.LodLevels;
        _lodNodes[chunk * levels + from].Visible = false;
        _lodNodes[chunk * levels + to].Visible = true;
    }

    void ITerrainHost.OnWater(int chunk) => ShowWater(chunk);

    void ITerrainHost.OnCollision(int chunk)
    {
    }

    void ITerrainHost.OnGroundMoved(Rect2I vertices) => ReheightObjects(vertices);

    // Creates, updates or frees a chunk's water surface.
    private void ShowWater(int chunk)
    {
        var ground = _ground!;
        var node = _waterNodes[chunk];
        if (ground.WaterMesh(chunk) is not { } mesh)
        {
            node?.Free();
            _waterNodes[chunk] = null;
            return;
        }

        if (node is null)
        {
            node = new MeshInstance3D
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"Water{chunk % ground.ChunksPerSide}_{chunk / ground.ChunksPerSide}"),
                Position = ground.ChunkOrigin(chunk),
                MaterialOverride = WaterMaterial ?? DefaultWaterMaterial,
                CastShadows = false,
            };
            _waterNodes[chunk] = node;
            AddChild(node); // unowned: generated, never saved
        }

        node.Mesh = mesh;
    }

    void ISceneSaveHook.OnSceneSaving(string scenePath) => Data?.SaveBeside(scenePath);

    // ── Queries ────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Aabb WaterBounds => Ground?.WaterBounds ?? Aabb.Empty;

    /// <inheritdoc />
    /// <remarks>Over a wet point of the map: the surface is <see cref="HeightAt"/> + <see cref="WaterDepthAt"/>; still water.</remarks>
    public bool TrySample(Vector3 position, out WaterSample sample)
    {
        sample = default;
        return Ground is { } ground && ground.TrySample(position, out sample);
    }

    /// <inheritdoc cref="TerrainGround.Contains"/>
    public bool Contains(float x, float z) => Ground is { } ground && ground.Contains(x, z);

    /// <inheritdoc cref="TerrainGround.HeightAt"/>
    public float HeightAt(float x, float z) => RequireGround().HeightAt(x, z);

    /// <inheritdoc cref="TerrainGround.NormalAt"/>
    public Vector3 NormalAt(float x, float z) => RequireGround().NormalAt(x, z);

    /// <inheritdoc cref="TerrainGround.SmoothNormalAt"/>
    public Vector3 SmoothNormalAt(float x, float z) => RequireGround().SmoothNormalAt(x, z);

    /// <inheritdoc cref="TerrainGround.SurfaceAt"/>
    public int SurfaceAt(float x, float z, bool ignoreWater = false) => RequireGround().SurfaceAt(x, z, ignoreWater);

    /// <inheritdoc cref="TerrainGround.SurfaceTagAt"/>
    public string? SurfaceTagAt(float x, float z, bool ignoreWater = false) => RequireGround().SurfaceTagAt(x, z, ignoreWater);

    /// <inheritdoc cref="TerrainGround.LayerWeightAt"/>
    public float LayerWeightAt(int layer, float x, float z) => RequireGround().LayerWeightAt(layer, x, z);

    /// <inheritdoc cref="TerrainGround.UserChannelAt"/>
    public byte UserChannelAt(int channel, float x, float z) => RequireGround().UserChannelAt(channel, x, z);

    /// <inheritdoc cref="TerrainGround.WaterDepthAt"/>
    public float WaterDepthAt(float x, float z) => RequireGround().WaterDepthAt(x, z);

    /// <inheritdoc cref="TerrainGround.Raycast"/>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out TerrainHit hit)
    {
        hit = default;
        return Ground is { } ground && ground.Raycast(origin, direction, maxDistance, out hit);
    }

    private TerrainData RequireData() => RequireGround().Data;

    // ── Edits (forwarded to the data: every edit rebuilds the touched chunks and raises Changed) ──

    /// <inheritdoc cref="TerrainData.GetHeights"/>
    public void GetHeights(Rect2I vertices, Span<float> destination) => RequireData().GetHeights(vertices, destination);

    /// <inheritdoc cref="TerrainData.SetHeights"/>
    public void SetHeights(Rect2I vertices, ReadOnlySpan<float> heights) => RequireData().SetHeights(vertices, heights);

    /// <inheritdoc cref="TerrainData.SetHeightsFrom"/>
    public void SetHeightsFrom(Func<float, float, float> height) => RequireData().SetHeightsFrom(height);

    /// <inheritdoc cref="TerrainData.SetWeights"/>
    public void SetWeights(Rect2I cells, ReadOnlySpan<float> weights) => RequireData().SetWeights(cells, weights);

    /// <inheritdoc cref="TerrainData.SetWeightsFrom"/>
    public void SetWeightsFrom(TerrainWeightGenerator weights) => RequireData().SetWeightsFrom(weights);

    /// <inheritdoc cref="TerrainData.SetWaterDepth"/>
    public void SetWaterDepth(Rect2I vertices, ReadOnlySpan<float> depthMeters) => RequireData().SetWaterDepth(vertices, depthMeters);

    /// <inheritdoc cref="TerrainData.SetWaterDepthFrom"/>
    public void SetWaterDepthFrom(Func<float, float, float> depth) => RequireData().SetWaterDepthFrom(depth);

    /// <inheritdoc cref="TerrainData.GetCells"/>
    public void GetCells(TerrainLayers layer, int image, Rect2I rect, Span<uint> destination) =>
        RequireData().GetCells(layer, image, rect, destination);

    /// <inheritdoc cref="TerrainData.SetCells"/>
    public void SetCells(TerrainLayers layer, int image, Rect2I rect, ReadOnlySpan<uint> source) =>
        RequireData().SetCells(layer, image, rect, source);

    /// <summary>
    /// Paints splat layer (Realistic) or surface id (Faceted) <paramref name="surface"/> over the cells whose centre is
    /// within <paramref name="radius"/> of world <paramref name="centerXZ"/> (see <see cref="TerrainData.PaintSurface"/>).
    /// </summary>
    public void PaintSurface(Vector2 centerXZ, float radius, int surface, float strength = 1f)
    {
        var o = GlobalPosition;
        RequireData().PaintSurface(centerXZ - new Vector2(o.X, o.Z), radius, surface, strength);
    }
}
