using System.Numerics;

namespace MainframeEngine;

/// <summary>What shows a <see cref="TerrainGround"/> in a world: the entity with a <see cref="Ecs.Terrain"/>.</summary>
internal interface ITerrainHost
{
    /// <summary>A chunk shows another level.</summary>
    void OnLevel(int chunk, int from, int to);

    /// <summary>A chunk's water surface is another one, or gone (<see cref="TerrainGround.WaterMesh"/>).</summary>
    void OnWater(int chunk);

    /// <summary>The faces of a chunk's collision shape are new.</summary>
    void OnCollision(int chunk);

    /// <summary>The ground under these vertices moved: what stands on it follows.</summary>
    void OnGroundMoved(Rect2I vertices);
}

/// <summary>
/// The ground of a <see cref="TerrainData"/> in a world (docs/worlds/terrain.md): its chunks' meshes and levels of detail, collision shapes, water, foliage and macro texture, and
/// every question about it. Every entity with a <see cref="Ecs.Terrain"/> has one: a system finds it with
/// <see cref="Ecs.Terrains"/>.
/// </summary>
/// <remarks>Main thread, and nothing it answers allocates. Questions are in the coordinates of the world; they clamp to the map.</remarks>
public sealed partial class TerrainGround : IWaterBody3D, IRenderResourceOwner
{
    /// <summary>What <see cref="SurfaceAt"/> returns where there is water.</summary>
    public const int WaterSurface = 255;

    /// <summary>Most LOD levels per chunk (Realistic).</summary>
    public const int MaxLodLevels = 4;

    /// <summary>Pixels per radian of the reference view the LOD error is projected with (1080 px over 60°).</summary>
    public const float LodPixelsPerRadian = 935f;

    /// <summary>The material chunks draw with when <see cref="Material"/> is null: matte grey.</summary>
    public static StandardMaterial3D DefaultMaterial { get; } = new()
    {
        ResourceName = "Terrain default",
        AlbedoColor = System.Drawing.Color.FromArgb(255, 150, 150, 145),
        Specular = 0.05f,
        Shininess = 8f,
    };

    private readonly Action<TerrainLayers, Rect2I, bool> _onEdited;
    private readonly TerrainData _data;
    private ITerrainHost? _host;
    private TerrainEdit? _edit;
    private bool _attached;
    private bool _built;
    private int _builtVersion;
    private int _levels;
    private int _chunks;
    private int _chunkQuads;
    private ArrayMesh[] _meshes = [];             // chunk · levels + level
    private float[] _lodErrors = [];              // chunk · levels + level (metres)
    private float[] _skirtDepth = [];             // per chunk
    private byte[] _currentLod = [];              // per chunk
    private int[][] _levelIndices = [];           // shared by every chunk
    private ConcavePolygonShape3D?[] _shapes = [];
    private bool[] _pendingCollision = [];
    private ArrayMesh?[] _water = [];             // per chunk, null when dry
    private Aabb _wetBounds = Aabb.Empty;         // terrain-local, wet vertices
    private TerrainMacroTexture? _macro;
    private Task<TerrainMacroTexture>? _macroBake; // the build's bake, on a worker thread
    private bool _macroDirty;
    private float _macroQuiet;
    private RenderServer? _server;
    private TerrainMaterial3D? _defaultFaceted;

    /// <summary>The macro texture on the GPU (ADR 0175; the render server uploads it the first frame it binds it).</summary>
    internal Texture2DArrayGpu? MacroGpu;

    /// <summary>The ground of <paramref name="data"/>, not built yet: questions need no more.</summary>
    internal TerrainGround(TerrainData data)
    {
        _data = data;
        _onEdited = OnDataEdited;
        Foliage = new TerrainFoliage(this);
    }

    /// <summary>The settings and layers.</summary>
    public TerrainData Data => _data;

    /// <summary>Where the map's corner is in the world.</summary>
    public Vector3 Position
    {
        get;
        internal set
        {
            if (value == field)
                return;
            RenderLane.Join(); // the macro texture's place
            field = value;
        }
    }

    /// <summary>What the log calls it.</summary>
    internal string Name { get; set; } = "Terrain";

    /// <summary>False hides the macro texture from the world's surfaces.</summary>
    internal bool Shown
    {
        get;
        set
        {
            if (value == field)
                return;
            RenderLane.Join();
            field = value;
        }
    } = true;

    /// <summary>What <see cref="TerrainData.FoliageTypes"/> grows on it.</summary>
    public TerrainFoliage Foliage { get; }

    /// <summary>What the chunks draw with; null: <see cref="DefaultMaterial"/>. A terrain material reads this ground's maps from then on.</summary>
    public Material? Material
    {
        get;
        internal set
        {
            if (ReferenceEquals(field, value))
                return;
            LinkMaterial(field, null);
            field = value;
            LinkMaterial(value, _data);
            if (MacroTextureEnabled && _built)
                _macroDirty = true;
        }
    }

    /// <summary>
    /// What the chunks draw with: <see cref="Material"/>, else for Faceted data the ground's own default
    /// <see cref="TerrainMaterial3D"/> (<see cref="TerrainMaterial3D.CreateDefault"/>, made on first use), else
    /// <see cref="DefaultMaterial"/>.
    /// </summary>
    public Material RenderMaterial
    {
        get
        {
            if (Material is { } material)
                return material;
            if (_data.Profile != TerrainProfile.Faceted)
                return DefaultMaterial;
            if (_defaultFaceted is null)
            {
                _defaultFaceted = TerrainMaterial3D.CreateDefault();
                _defaultFaceted.Ground = _data;
            }

            return _defaultFaceted;
        }
    }

    private void LinkMaterial(Material? material, TerrainData? data)
    {
        if (material is TerrainSplatMaterial3D splat && (data is not null || ReferenceEquals(splat.Ground, _data)))
            splat.Ground = data;
        if (material is TerrainMaterial3D faceted && (data is not null || ReferenceEquals(faceted.Ground, _data)))
            faceted.Ground = data;
    }

    // ── Neighbours (ADR 0296) ──────────────────────────────────────────────────

    private readonly TerrainGround?[] _neighbors = new TerrainGround?[4]; // by edge: 0 = −Z, 1 = +Z, 2 = −X, 3 = +X (FillLevel's order)

    /// <summary>
    /// The ground past this one's −X edge (x = 0), for worlds of several terrains (ADR 0296). Neighbours are mutual:
    /// setting one also sets the other's opposite side (and unlinks a previous one). A neighbour's border chunks hang
    /// their LOD skirts (cracks between levels across the edge stay hidden) and shade the edge vertices with normals across
    /// it, read from the neighbour's heights when its data has the same vertex count and spacing. The tiles are placed
    /// edge to edge by their positions and share the edge row of heights. Runtime only, not saved.
    /// </summary>
    public TerrainGround? NeighborNegativeX { get => _neighbors[2]; internal set => SetNeighbor(2, value); }

    /// <summary>The tile past the +X edge (x = <see cref="TerrainData.SizeMeters"/>); see <see cref="NeighborNegativeX"/>.</summary>
    public TerrainGround? NeighborPositiveX { get => _neighbors[3]; internal set => SetNeighbor(3, value); }

    /// <summary>The tile past the −Z edge (z = 0); see <see cref="NeighborNegativeX"/>.</summary>
    public TerrainGround? NeighborNegativeZ { get => _neighbors[0]; internal set => SetNeighbor(0, value); }

    /// <summary>The tile past the +Z edge (z = <see cref="TerrainData.SizeMeters"/>); see <see cref="NeighborNegativeX"/>.</summary>
    public TerrainGround? NeighborPositiveZ { get => _neighbors[1]; internal set => SetNeighbor(1, value); }

    internal void SetNeighbor(int edge, TerrainGround? value)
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
        RebuildBorder(edge, 0, int.MaxValue);
    }

    /// <summary>
    /// Refills the built chunks along <paramref name="edge"/> that hold edge vertices <paramref name="first"/> to
    /// <paramref name="last"/> (skirts, edge normals).
    /// </summary>
    private void RebuildBorder(int edge, int first, int last)
    {
        if (!_built)
            return;
        var end = _chunks - 1;
        for (var k = Math.Max(first - 1, 0) / _chunkQuads; k <= Math.Min(last / _chunkQuads, end); k++)
        {
            var (cx, cz) = edge switch { 0 => (k, 0), 1 => (k, end), 2 => (0, k), _ => (end, k) };
            FillChunk(cx, cz);
        }
    }

    // The height of vertex (i, j) of the neighbour past edge, when it has the same grid as this terrain.
    private bool TryNeighborHeight(int edge, int i, int j, out float height)
    {
        height = 0f;
        var data = _data;
        if (_neighbors[edge]?._data is not { IsLoaded: true, Profile: TerrainProfile.Realistic } other ||
            other.VerticesPerSide != data.VerticesPerSide || other.VertexSpacing != data.VertexSpacing)
            return false;
        height = other.BedHeights[j * other.VerticesPerSide + i];
        return true;
    }

    /// <summary>
    /// The smooth normal of vertex (<paramref name="i"/>, <paramref name="j"/>): <see cref="TerrainGrid.VertexNormal"/>,
    /// whose differences on a border with a neighbour reach across the shared edge, so both tiles shade it alike.
    /// </summary>
    private Vector3 VertexNormal(TerrainData data, int i, int j)
    {
        var q = data.Quads;
        if (i > 0 && i < q && j > 0 && j < q)
            return data.Grid.VertexNormal(data.BedHeights, i, j);
        var h = data.BedHeights;
        var stride = data.VerticesPerSide;
        var here = h[j * stride + i];
        float xs = 0, zs = 0; // spans in quads
        float x0, x1, z0, z1;
        if (i > 0) { x0 = h[j * stride + i - 1]; xs++; }
        else if (TryNeighborHeight(2, q - 1, j, out x0)) xs++;
        else x0 = here;
        if (i < q) { x1 = h[j * stride + i + 1]; xs++; }
        else if (TryNeighborHeight(3, 1, j, out x1)) xs++;
        else x1 = here;
        if (j > 0) { z0 = h[(j - 1) * stride + i]; zs++; }
        else if (TryNeighborHeight(0, i, q - 1, out z0)) zs++;
        else z0 = here;
        if (j < q) { z1 = h[(j + 1) * stride + i]; zs++; }
        else if (TryNeighborHeight(1, i, 1, out z1)) zs++;
        else z1 = here;
        var spacing = data.Grid.Spacing;
        return Vector3.Normalize(new Vector3(-(x1 - x0) / (xs * spacing), 1f, -(z1 - z0) / (zs * spacing)));
    }

    /// <summary>What the pond and lake surfaces (from the water layer) draw with; null: <see cref="DefaultWaterMaterial"/>.</summary>
    public Material? WaterMaterial { get; internal set; }

    /// <summary>The pond material when <see cref="WaterMaterial"/> is null: a default <see cref="WaterMaterial3D"/>.</summary>
    public static WaterMaterial3D DefaultWaterMaterial => RiverWater.DefaultMaterial;

    /// <inheritdoc cref="Ecs.Terrain.MacroTexture"/>
    public bool MacroTextureEnabled
    {
        get;
        internal set
        {
            if (field == value)
                return;
            field = value;
            if (!value)
                ReleaseMacro();
            else if (_built)
                RebakeMacroTexture();
        }
    }

    /// <summary>Texels per side of <see cref="MacroTexture"/>.</summary>
    public int MacroTextureResolution
    {
        get;
        internal set
        {
            value = Math.Clamp(value, 64, 4096);
            if (field == value)
                return;
            field = value;
            if (MacroTextureEnabled && _built)
                _macroDirty = true;
        }
    } = TerrainMacroTexture.DefaultResolution;

    /// <summary>The baked macro texture (ADR 0175), or null (<see cref="MacroTextureEnabled"/> off, or not built yet).</summary>
    public TerrainMacroTexture? MacroTexture => _macro;

    /// <summary>Bakes <see cref="MacroTexture"/> now from the data and material (needs a built terrain); returns it.</summary>
    public TerrainMacroTexture? RebakeMacroTexture()
    {
        _macroDirty = false;
        _macroBake = null; // a running build-time bake is superseded
        if (!_data.IsLoaded)
            return _macro;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        RenderLane.Join();
        _macro = TerrainMacroTexture.Bake(_data, Material, MacroTextureResolution);
        Log.Info($"[Terrain] '{Name}': macro texture {_macro.Resolution}² baked in {watch.Elapsed.TotalMilliseconds:0} ms.");
        return _macro;
    }

    /// <summary>True while the build's macro bake runs on its worker thread.</summary>
    public bool IsBakingMacroTexture => _macroBake is not null;

    private void StartMacroBake()
    {
        var data = _data;
        var material = Material;
        var resolution = MacroTextureResolution;
        var name = Name;
        _macroBake = Task.Run(() =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var macro = TerrainMacroTexture.Bake(data, material, resolution);
            Log.Info($"[Terrain] '{name}': macro texture {macro.Resolution}² baked in {watch.Elapsed.TotalMilliseconds:0} ms (worker thread).");
            return macro;
        });
    }

    private void ReleaseMacro()
    {
        _macroBake = null;
        RenderLane.Join();
        _macro = null;
        _macroDirty = false;
        ReleaseMacroGpu();
    }

    private void ReleaseMacroGpu()
    {
        MacroGpu?.Dispose(); // deletion-queued: frames in flight keep it
        MacroGpu = null;
        _server?.Untrack(this);
        _server = null;
    }

    /// <summary>Called by the render server when it uploads the macro texture, so a shutdown with the terrain alive frees it.</summary>
    internal void TrackRenderResources(RenderServer server)
    {
        if (ReferenceEquals(_server, server))
            return;
        _server?.Untrack(this);
        _server = server;
        server.Track(this);
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        MacroGpu?.Dispose();
        MacroGpu = null;
        _server = null;
    }

    /// <summary>Realistic chunk LOD: above 1 keeps finer levels further away, below 1 drops them sooner.</summary>
    public float LodBias { get; internal set; } = 1f;

    /// <inheritdoc cref="Ecs.Terrain.FoliageDensity"/>
    public float FoliageDensityScale
    {
        get;
        internal set => field = Math.Clamp(value, 0f, 1f);
    } = 1f;

    /// <inheritdoc cref="Ecs.Terrain.FoliageDistance"/>
    public float FoliageDistanceScale
    {
        get;
        internal set => field = Math.Clamp(value, 0.1f, 100f);
    } = 1f;

    /// <summary>Records edits for undo (<see cref="TerrainEdit.Begin"/> / <see cref="TerrainEdit.End"/>).</summary>
    public TerrainEdit Edit => _edit ??= new TerrainEdit(this);

    /// <summary>Raised synchronously after every edit with what changed.</summary>
    public event Action<TerrainChange>? Changed;

    /// <summary>LOD levels per chunk (1 for Faceted; 0 before the chunks are built).</summary>
    public int LodLevels => _levels;

    /// <summary>Chunks per side (0 before they are built).</summary>
    public int ChunksPerSide => _chunks;

    /// <summary>The LOD level chunk (<paramref name="cx"/>, <paramref name="cz"/>) shows.</summary>
    public int GetChunkLod(int cx, int cz) => _currentLod[cz * _chunks + cx];

    /// <summary>The mesh of level <paramref name="lod"/> of chunk (<paramref name="cx"/>, <paramref name="cz"/>), from <see cref="ChunkOrigin"/>.</summary>
    public ArrayMesh GetChunkMesh(int cx, int cz, int lod) => _meshes[(cz * _chunks + cx) * _levels + lod];

    /// <summary>The largest height difference (metres) between level <paramref name="lod"/> of a chunk and its LOD 0.</summary>
    public float GetChunkLodError(int cx, int cz, int lod) => _lodErrors[(cz * _chunks + cx) * _levels + lod];

    /// <summary>The collision shape of chunk (<paramref name="cx"/>, <paramref name="cz"/>), or null without collision.</summary>
    public ConcavePolygonShape3D? GetChunkShape(int cx, int cz) => _shapes.Length == 0 ? null : _shapes[cz * _chunks + cx];

    /// <summary>The water surface of chunk (<paramref name="cx"/>, <paramref name="cz"/>) (ponds, lakes), or null where it is dry.</summary>
    public ArrayMesh? GetChunkWater(int cx, int cz) => _water.Length == 0 ? null : _water[cz * _chunks + cx];

    /// <summary>The corner of a chunk, from the map's.</summary>
    internal Vector3 ChunkOrigin(int chunk)
    {
        var size = _chunkQuads * _data.VertexSpacing;
        return new Vector3(chunk % _chunks * size, 0f, chunk / _chunks * size);
    }

    /// <summary>Whether the chunks are there.</summary>
    internal bool IsBuilt => _built;

    internal int LevelOf(int chunk) => _currentLod[chunk];

    internal int ChunkCount => _chunks * _chunks;

    internal ArrayMesh MeshOf(int chunk, int level) => _meshes[chunk * _levels + level];

    /// <summary>Makes what physics needs of the chunks on the calling thread, before a body asks: the frame that a tile comes in would wait for it.</summary>
    internal void BuildColliders(CancellationToken token)
    {
        foreach (var shape in _shapes)
        {
            token.ThrowIfCancellationRequested();
            if (shape is { Faces.Length: > 0 })
                JoltShapes.Get(shape, Basis.Identity, out _);
        }
    }

    internal ConcavePolygonShape3D? ShapeOf(int chunk) => _shapes.Length == 0 ? null : _shapes[chunk];

    internal ArrayMesh? WaterMesh(int chunk) => _water[chunk];

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    /// <summary>In a world, shown by <paramref name="host"/>: edits to the data are followed from here on, and those since the build caught up with. Needs <see cref="Build"/>.</summary>
    internal void Attach(ITerrainHost host)
    {
        _host = host;
        if (_attached)
            return;
        _attached = true;
        _data.Edited += _onEdited;
        if (_builtVersion != _data.Version)
            RefreshAll();
    }

    /// <summary>Out of the world.</summary>
    internal void Detach()
    {
        if (_attached)
            _data.Edited -= _onEdited;
        _attached = false;
        ReleaseMacroGpu();
    }

    /// <summary>Nothing shows it any more: lets go of its neighbours and materials.</summary>
    internal void Release()
    {
        Detach();
        _host = null;
        for (var edge = 0; edge < 4; edge++)
            SetNeighbor(edge, null);
        LinkMaterial(Material, null);
        ReleaseMacro();
    }

    /// <summary>Takes up a finished bake of the macro texture, and bakes it again once edits pause (a stroke edits every frame).</summary>
    internal void Process(float delta)
    {
        if (_macroBake is { IsCompleted: true } bake)
        {
            _macroBake = null;
            if (bake.IsCompletedSuccessfully && MacroTextureEnabled)
            {
                RenderLane.Join();
                _macro = bake.Result;
            }
            else if (bake.Exception is { } e)
                Log.Error($"[Terrain] '{Name}': the macro texture bake failed: {e.InnerException?.Message ?? e.Message}");
        }

        if (_macroDirty && (_macroQuiet += delta) >= 0.5f)
            RebakeMacroTexture();
    }
}
