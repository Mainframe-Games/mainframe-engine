using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A terrain's settings and layers (G8a): a square height grid with origin at the map corner, and per-cell or
/// per-vertex image layers. The resource (<c>terrain.mfres</c>) holds only the knobs; the pixels are images in its
/// folder, written on scene save (<see cref="SaveLayers"/>) and read on first use (<see cref="EnsureLoaded"/>):
/// <list type="table">
/// <item><term><c>heightmap.png</c></term><description>16-bit grey, (N+1)²: <c>h = HeightMin + v / 65535 · (HeightMax − HeightMin)</c></description></item>
/// <item><term><c>splat-0.png</c>, <c>splat-1.png</c>, <c>splat-2.png</c></term><description>Realistic: RGBA8 per cell, weights of layers 0–3, 4–7 and 8–11 (sum 255 over the three; <c>splat-2.png</c> only once layers 8–11 hold weight)</description></item>
/// <item><term><c>ground.png</c></term><description>Realistic: RGBA8 per cell, how the colour of the ground varies and how wet it is (<see cref="TerrainLayers.Ground"/>; only once it changes something)</description></item>
/// <item><term><c>surface.png</c></term><description>Faceted: RGBA8 per cell, R = surface id</description></item>
/// <item><term><c>user.png</c></term><description>RGBA8 per cell: four game-defined channels</description></item>
/// <item><term><c>water.png</c></term><description>RGBA8 per vertex, R = water depth as a fraction of <see cref="MaxWaterDepth"/></description></item>
/// <item><term><c>objects.json</c></term><description>the scattered objects (<see cref="Objects"/>) with their stable ids</description></item>
/// </list>
/// A missing file loads as its default, so code-made data needs no files at all (<see cref="Create"/>).
/// </summary>
/// <remarks>
/// <see cref="Profile"/>, <see cref="SizeMeters"/>, <see cref="VertexSpacing"/>, <see cref="ChunkMeters"/>, the height
/// range and the diagonal are fixed once the layers are loaded: import a resampled heightmap into new data to change
/// them. Heights are quantised to the 16-bit step as they are written, so saving and loading gives back the same floats.
/// Edit through a <see cref="Ecs.Terrain"/> (or these methods: terrains using the data rebuild the touched chunks).
/// </remarks>
[EditorIcon("mountain")]
public sealed partial class TerrainData : Resource
{
    /// <summary>The layer folder's resource file name.</summary>
    public const string ResourceFileName = "terrain.mfres";

    public const string HeightmapFile = "heightmap.png";
    public const string SurfaceFile = "surface.png";
    public const string UserFile = "user.png";
    public const string WaterFile = "water.png";

    /// <summary>The file of the ground map (<see cref="TerrainLayers.Ground"/>).</summary>
    public const string GroundFile = "ground.png";

    /// <summary>Painted foliage density images: <c>foliage-0.png</c> holds types 0–3 in RGBA, <c>foliage-1.png</c> types 4–7.</summary>
    public const int PaintedFoliageTypes = 8;

    /// <summary>Realistic splat layers (three RGBA8 weight maps; the third exists only once layers 8–11 hold weight).</summary>
    public const int MaxLayers = 12;

    /// <summary>Splat layers in the first two weight maps (all a terrain had before <c>splat-2.png</c>).</summary>
    private const int BaseLayers = 8;

    /// <summary>Largest vertex count per side (2049 × 2049 vertices).</summary>
    public const int MaxVerticesPerSide = 2049;

    private float[]? _heights;   // quantised heights (the water surface where there is water)
    private float[]? _bed;       // heights − water depth: what is drawn, collided and queried
    private byte[]? _water;      // RGBA8 per vertex
    private byte[]? _splat0;     // Realistic, RGBA8 per cell
    private byte[]? _splat1;
    private byte[]? _splat2;     // layers 8–11: null (all zero) until one of them holds weight
    private byte[]? _ground;     // Realistic, RGBA8 per cell: colour × and wetness; null while it changes nothing
    private byte[]? _surface;    // Faceted, RGBA8 per cell
    private byte[]? _user;       // RGBA8 per cell
    private byte[]? _foliage0;   // painted foliage density, types 0–3 (RGBA8 per cell; null until painted or loaded)
    private byte[]? _foliage1;   // types 4–7
    private float[] _chunkMin = [];
    private float[] _chunkMax = [];
    private readonly Texture2D?[] _splatTextures = new Texture2D?[3];
    private Texture2D? _surfaceTexture;
    private Texture2D? _userTexture;
    private Texture2DArray? _splatArray;
    private LayerFiles _dirty;
    private string? _savedFolder;
    private int _version;
    private TerrainGrid _grid;

    [Flags]
    private enum LayerFiles : ushort
    {
        None = 0,
        Heightmap = 1,
        Splat0 = 2,
        Splat1 = 4,
        Surface = 8,
        User = 16,
        Water = 32,
        Splat2 = 64,
        Foliage0 = 128,
        Foliage1 = 256,
        Ground = 512,
        All = 1023,
    }

    /// <summary>
    /// A new, empty terrain of <paramref name="sizeMeters"/> at <paramref name="vertexSpacing"/> with the profile's
    /// defaults (Realistic: 64-quad chunks, heights −64..192 m; Faceted: 16-quad chunks, −16..48 m).
    /// <paramref name="chunkMeters"/> 0 picks the default. Usable at once: no folder, no files.
    /// </summary>
    public static TerrainData Create(TerrainProfile profile, int sizeMeters, float vertexSpacing, int chunkMeters = 0)
    {
        var data = new TerrainData
        {
            Profile = profile,
            SizeMeters = sizeMeters,
            VertexSpacing = vertexSpacing,
            ChunkMeters = chunkMeters > 0 ? chunkMeters : (int)MathF.Round((profile == TerrainProfile.Realistic ? 64 : 16) * vertexSpacing),
            HeightMin = profile == TerrainProfile.Realistic ? -64f : -16f,
            HeightMax = profile == TerrainProfile.Realistic ? 192f : 48f,
        };
        data.Validate();
        data.EnsureLoaded();
        return data;
    }

    // ── Knobs ──────────────────────────────────────────────────────────────────

    /// <summary>Faceted or Realistic (fixed once created).</summary>
    [Export]
    public TerrainProfile Profile { get; set { ThrowIfLoaded(); field = value; } } = TerrainProfile.Realistic;

    /// <summary>Side length in metres (Realistic ≤ 2048, Faceted ≤ 1024).</summary>
    [Export(Range = "16,2048,1")]
    public int SizeMeters { get; set { ThrowIfLoaded(); field = value; } } = 1024;

    /// <summary>Metres between vertices (Realistic 0.5–1, Faceted 2).</summary>
    [Export(Range = "0.25,4,0.25")]
    public float VertexSpacing { get; set { ThrowIfLoaded(); field = value; } } = 1f;

    /// <summary>Chunk side in metres: <see cref="ChunkQuads"/> = ChunkMeters / VertexSpacing must be even and divide the map.</summary>
    [Export(Range = "4,256,1")]
    public int ChunkMeters { get; set { ThrowIfLoaded(); field = value; } } = 64;

    /// <summary>Height of 16-bit value 0.</summary>
    [Export]
    public float HeightMin { get; set { ThrowIfLoaded(); field = value; } } = -64f;

    /// <summary>Height of 16-bit value 65535.</summary>
    [Export]
    public float HeightMax { get; set { ThrowIfLoaded(); field = value; } } = 192f;

    /// <summary>How quads split into triangles.</summary>
    [Export]
    public TerrainDiagonal Diagonal { get; set { ThrowIfLoaded(); field = value; } } = TerrainDiagonal.Checkerboard;

    /// <summary>Water depth of a full water layer (R = 255), in metres: the bed is the height minus the depth.</summary>
    [Export(Range = "0.1,16,0.1")]
    public float MaxWaterDepth { get; set { ThrowIfLoaded(); field = value; } } = 1.2f;

    /// <summary>Collision layer of the terrain's chunk bodies.</summary>
    [Export]
    public uint CollisionLayer { get; set; } = 1;

    /// <summary>Collision mask of the terrain's chunk bodies (static: 0 is usual).</summary>
    [Export]
    public uint CollisionMask { get; set; }

    [Export]
    public TerrainCollisionMode CollisionMode { get; set; } = TerrainCollisionMode.All;

    /// <summary>Whether the chunks cast shadows.</summary>
    [Export]
    public bool CastShadows { get; set; } = true;

    /// <summary>A mark of the heights that <see cref="TerrainGenerator"/> wrote, empty for a terrain made another way: <see cref="TerrainGenerator.IsUntouched"/>.</summary>
    [Export]
    public string GeneratedHash { get; set => field = value ?? ""; } = "";

    /// <summary>The same for the splat layers that the generator laid by <see cref="TerrainRecipe.Surfaces"/>.</summary>
    [Export]
    public string GeneratedSurfaceHash { get; set => field = value ?? ""; } = "";

    /// <summary>
    /// The rivers that <see cref="RiversAndLakes"/> found, from the corner of the terrain. Their channels are in the ground already: give each to an <see cref="Ecs.River"/> on an entity
    /// where the terrain is, and do not carve it.
    /// </summary>
    [Export]
    public List<Curve3D> Rivers { get; set => field = value ?? []; } = [];

    /// <summary>
    /// The foliage scattered over the terrain (grass, ferns, pebbles; ADR 0157), drawn by the terrain's
    /// <see cref="TerrainFoliage"/>. Indices are part of each type's placement hash: append new types at the end.
    /// </summary>
    [Export]
    public FoliageType[] FoliageTypes { get; set => field = value ?? []; } = [];

    /// <summary>Where there is no ground: the mouths of caves and the like. Assign a new list to change them; a change inside the list is not seen.</summary>
    [Export]
    public List<TerrainHole> Holes
    {
        get;
        set
        {
            field = value ?? [];
            if (!IsLoaded)
                return;
            CutHoles();
            Commit(TerrainLayers.Holes, new Rect2I(0, 0, CellsPerSide, CellsPerSide), LayerFiles.None);
        }
    } = [];

    private bool[]? _holeQuads; // per quad, null without holes

    /// <summary>The quads without ground, row by row; empty when there are none.</summary>
    internal ReadOnlySpan<bool> HoleQuads => _holeQuads;

    /// <summary>Whether quad (<paramref name="i"/>, <paramref name="j"/>) has no ground.</summary>
    internal bool IsHoleQuad(int i, int j) => _holeQuads is { } quads && quads[j * Quads + i];

    private void CutHoles()
    {
        _holeQuads = null;
        if (Holes.Count == 0)
            return;
        var (quads, any) = (new bool[Quads * Quads], false);
        foreach (var hole in Holes)
            hole.Cut(quads, Quads, VertexSpacing, ref any);
        _holeQuads = any ? quads : null;
    }

    // ── Derived sizes ──────────────────────────────────────────────────────────

    /// <summary>Quads per side (N).</summary>
    public int Quads => (int)MathF.Round(SizeMeters / VertexSpacing);

    /// <summary>Vertices per side (N + 1): the heightmap and water images' size.</summary>
    public int VerticesPerSide => Quads + 1;

    /// <summary>Paint cell size: the vertex spacing (Realistic) or half of it (Faceted).</summary>
    public float CellSize => Profile == TerrainProfile.Realistic ? VertexSpacing : VertexSpacing * 0.5f;

    /// <summary>Cells per side: the cell images' size.</summary>
    public int CellsPerSide => Profile == TerrainProfile.Realistic ? Quads : Quads * 2;

    /// <summary>Cells per quad side (1 Realistic, 2 Faceted).</summary>
    public int CellsPerQuad => Profile == TerrainProfile.Realistic ? 1 : 2;

    /// <summary>Quads per chunk side.</summary>
    public int ChunkQuads => (int)MathF.Round(ChunkMeters / VertexSpacing);

    /// <summary>Chunks per side.</summary>
    public int ChunksPerSide => Quads / ChunkQuads;

    /// <summary>The height grid's maths.</summary>
    public TerrainGrid Grid => _heights is not null ? _grid : new(Quads, VertexSpacing, Diagonal);

    /// <summary>Bumped by every edit.</summary>
    public int Version => _version;

    /// <summary>True once the layers are in memory (<see cref="EnsureLoaded"/>).</summary>
    public bool IsLoaded => _heights is not null;

    /// <summary>
    /// The folder the layer images are read from and saved to: set explicitly, else the folder of
    /// <see cref="Resource.ResourcePath"/>; null for code-made data that was never saved.
    /// </summary>
    public string? LayerFolder
    {
        get
        {
            if (field is not null)
                return field;
            return ResourcePath is { } path ? Path.GetDirectoryName(AssetDatabase.Current.ToAbsolutePath(path)) : null;
        }
        set;
    }

    /// <summary>Checks the knobs; throws <see cref="InvalidDataException"/> describing the first problem.</summary>
    public void Validate()
    {
        var maxSize = Profile == TerrainProfile.Realistic ? 2048 : 1024;
        if (SizeMeters <= 0 || SizeMeters > maxSize)
            throw new InvalidDataException($"Terrain size {SizeMeters} m is outside 1..{maxSize} m for the {Profile} profile.");
        if (!(VertexSpacing > 0) || !float.IsFinite(VertexSpacing))
            throw new InvalidDataException($"Vertex spacing {VertexSpacing} must be positive.");
        var quads = SizeMeters / VertexSpacing;
        if (MathF.Abs(quads - MathF.Round(quads)) > 1e-4f)
            throw new InvalidDataException($"Size {SizeMeters} m is not a whole number of {VertexSpacing} m quads.");
        if (Quads + 1 > MaxVerticesPerSide)
            throw new InvalidDataException($"{Quads + 1} vertices per side is more than {MaxVerticesPerSide}.");
        var chunkQuads = ChunkMeters / VertexSpacing;
        if (ChunkMeters <= 0 || MathF.Abs(chunkQuads - MathF.Round(chunkQuads)) > 1e-4f)
            throw new InvalidDataException($"Chunk size {ChunkMeters} m is not a whole number of {VertexSpacing} m quads.");
        if (ChunkQuads < 2 || ChunkQuads % 2 != 0 || Quads % ChunkQuads != 0)
            throw new InvalidDataException($"Chunks of {ChunkQuads} quads must be even and divide the map's {Quads} quads.");
        if (!(HeightMax > HeightMin) || !float.IsFinite(HeightMin) || !float.IsFinite(HeightMax))
            throw new InvalidDataException($"Height range {HeightMin}..{HeightMax} m is empty.");
        if (!(MaxWaterDepth > 0) || !float.IsFinite(MaxWaterDepth))
            throw new InvalidDataException($"Max water depth {MaxWaterDepth} m must be positive.");
    }

    private void ThrowIfLoaded()
    {
        if (_heights is not null)
            throw new InvalidOperationException("Terrain sizes, profile and height range are fixed once its layers are loaded.");
    }

    // ── Quantising ─────────────────────────────────────────────────────────────

    /// <summary>The height of one 16-bit step.</summary>
    public float HeightStep => (HeightMax - HeightMin) / 65535f;

    /// <summary>The 16-bit value of <paramref name="height"/> (clamped to the range).</summary>
    public ushort EncodeHeight(float height)
    {
        var v = MathF.Round((height - HeightMin) / HeightStep);
        return float.IsNaN(v) ? (ushort)0 : (ushort)Math.Clamp(v, 0f, 65535f);
    }

    /// <summary>The height of 16-bit value <paramref name="value"/>.</summary>
    public float DecodeHeight(ushort value) => HeightMin + value * HeightStep;

    /// <summary><paramref name="height"/> rounded to the 16-bit step and clamped to the range: what a write stores.</summary>
    public float QuantizeHeight(float height) => DecodeHeight(EncodeHeight(height));

    // ── Loading ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Loads the layers from <see cref="LayerFolder"/> (missing files, or no folder, give the defaults: flat at height
    /// 0, layer 0 everywhere, no water). Called by <see cref="Ecs.Terrain"/> when it builds; idempotent.
    /// </summary>
    public void EnsureLoaded()
    {
        if (_heights is not null)
            return;
        Validate();
        var folder = LayerFolder;
        var vertices = VerticesPerSide;
        var cells = CellsPerSide;

        var heights = new float[vertices * vertices];
        var heightPath = folder is null ? null : Path.Combine(folder, HeightmapFile);
        if (heightPath is not null && ContentFiles.Exists(heightPath))
        {
            var image = Png.ReadGray16(heightPath);
            RequireSize(image.Width, image.Height, vertices, HeightmapFile);
            for (var i = 0; i < heights.Length; i++)
                heights[i] = DecodeHeight(image.Pixels[i]);
        }
        else
        {
            Array.Fill(heights, QuantizeHeight(0f));
        }

        var water = LoadRgba(folder, WaterFile, vertices, default);
        byte[]? splat0 = null, splat1 = null, splat2 = null, ground = null, surface = null;
        if (Profile == TerrainProfile.Realistic)
        {
            splat0 = LoadRgba(folder, SplatFile(0), cells, 0x000000FFu);
            splat1 = LoadRgba(folder, SplatFile(1), cells, 0u);
            if (folder is not null && ContentFiles.Exists(Path.Combine(folder, SplatFile(2))))
                splat2 = LoadRgba(folder, SplatFile(2), cells, 0u); // else layers 8–11 are zero, with no map
            if (folder is not null && ContentFiles.Exists(Path.Combine(folder, GroundFile)))
                ground = LoadRgba(folder, GroundFile, cells, TerrainGroundMap.Neutral);
        }
        else
        {
            surface = LoadRgba(folder, SurfaceFile, cells, 0u);
        }

        var user = LoadRgba(folder, UserFile, cells, 0u);
        // Painted foliage density: only when a file exists (else made on the first paint), 4 B a cell each.
        var foliage0 = folder is not null && ContentFiles.Exists(Path.Combine(folder, FoliageFile(0))) ? LoadRgba(folder, FoliageFile(0), cells, 0u) : null;
        var foliage1 = folder is not null && ContentFiles.Exists(Path.Combine(folder, FoliageFile(1))) ? LoadRgba(folder, FoliageFile(1), cells, 0u) : null;

        _grid = new TerrainGrid(Quads, VertexSpacing, Diagonal);
        _heights = heights;
        _water = water;
        _splat0 = splat0;
        _splat1 = splat1;
        _splat2 = splat2;
        _ground = ground;
        _surface = surface;
        _user = user;
        _foliage0 = foliage0;
        _foliage1 = foliage1;
        _bed = new float[heights.Length];
        var chunks = ChunksPerSide;
        _chunkMin = new float[chunks * chunks];
        _chunkMax = new float[chunks * chunks];
        UpdateBed(new Rect2I(0, 0, vertices, vertices));
        CutHoles();
        _dirty = LayerFiles.None;
        _savedFolder = folder;
    }

    /// <summary>The painted foliage file of <paramref name="image"/> (0: foliage types 0–3, 1: types 4–7).</summary>
    public static string FoliageFile(int image) => image switch
    {
        0 => "foliage-0.png",
        1 => "foliage-1.png",
        _ => throw new ArgumentOutOfRangeException(nameof(image), image, "Foliage images are 0 and 1."),
    };

    /// <summary>
    /// The painted density (0..1) of foliage type <paramref name="type"/> (0–7) in cell (<paramref name="u"/>,
    /// <paramref name="v"/>): 0 where nothing was painted. <see cref="FoliageType.AutoGrowth"/> adds the type's own rule.
    /// </summary>
    public float GetFoliageDensity(int type, int u, int v)
    {
        EnsureLoaded();
        if ((uint)type >= PaintedFoliageTypes)
            return 0f;
        var pixels = type < 4 ? _foliage0 : _foliage1;
        if (pixels is null)
            return 0f;
        var size = CellsPerSide;
        u = Math.Clamp(u, 0, size - 1);
        v = Math.Clamp(v, 0, size - 1);
        return pixels[(v * size + u) * 4 + (type & 3)] / 255f;
    }

    /// <summary>Whether any foliage density was painted (a foliage image exists).</summary>
    public bool HasPaintedFoliage => _foliage0 is not null || _foliage1 is not null;

    private byte[]? FoliagePixels(int image, bool write)
    {
        if (image == 0)
            return _foliage0 ??= write ? new byte[CellsPerSide * CellsPerSide * 4] : null;
        return _foliage1 ??= write ? new byte[CellsPerSide * CellsPerSide * 4] : null;
    }

    /// <summary>The splat image file of <paramref name="image"/> (0: layers 0–3, 1: layers 4–7, 2: layers 8–11).</summary>
    public static string SplatFile(int image) => image switch
    {
        0 => "splat-0.png",
        1 => "splat-1.png",
        2 => "splat-2.png",
        _ => throw new ArgumentOutOfRangeException(nameof(image), image, "Splat images are 0, 1 and 2."),
    };

    /// <summary>
    /// The splat weight maps in use (Realistic): 2, or 3 once layers 8–11 hold weight (<c>splat-2.png</c> was loaded or
    /// one of those layers was written). The third map stays once made; it saves no file while it is all zero.
    /// </summary>
    public int SplatImageCount => _splat2 is null ? 2 : 3;

    /// <summary>The terrain has a ground map (<see cref="TerrainLayers.Ground"/>): <c>ground.png</c> was loaded, or one was written. It saves no file while it changes nothing.</summary>
    public bool HasGroundMap => _ground is not null;

    private byte[] MakeGround()
    {
        var pixels = new byte[CellsPerSide * CellsPerSide * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            WritePacked(pixels, i, TerrainGroundMap.Neutral);
        return pixels;
    }

    private static byte[] LoadRgba(string? folder, string file, int size, uint fill)
    {
        var pixels = new byte[size * size * 4];
        var path = folder is null ? null : Path.Combine(folder, file);
        if (path is not null && ContentFiles.Exists(path))
        {
            var image = Png.ReadRgba8(path);
            RequireSize(image.Width, image.Height, size, file);
            image.Pixels.CopyTo(pixels, 0);
        }
        else if (fill != 0)
        {
            for (var i = 0; i < pixels.Length; i += 4)
                WritePacked(pixels, i, fill);
        }

        return pixels;
    }

    private static void RequireSize(int width, int height, int size, string file)
    {
        if (width != size || height != size)
            throw new InvalidDataException($"Terrain layer '{file}' is {width}×{height}; expected {size}×{size}.");
    }

    // ── Saving ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Writes the changed layers into <paramref name="folder"/> (default: <see cref="LayerFolder"/>), each to a
    /// temporary file then renamed. Layers at their defaults are not written (an existing file is deleted), so a
    /// folder may hold only <c>terrain.mfres</c>. Saving to a new folder writes every non-default layer.
    /// </summary>
    public void SaveLayers(string? folder = null)
    {
        folder ??= LayerFolder ?? throw new InvalidOperationException("The terrain data has no folder: pass one or save it as a resource.");
        if (_heights is null)
            return; // never loaded: nothing changed
        folder = Path.GetFullPath(folder);
        var write = string.Equals(folder, _savedFolder is null ? null : Path.GetFullPath(_savedFolder), StringComparison.Ordinal)
            ? _dirty
            : LayerFiles.All;
        Directory.CreateDirectory(folder);
        var vertices = VerticesPerSide;
        var cells = CellsPerSide;

        if ((write & LayerFiles.Heightmap) != 0)
        {
            var path = Path.Combine(folder, HeightmapFile);
            var flat = EncodeHeight(0f);
            var encoded = new ushort[_heights.Length];
            var isDefault = true;
            for (var i = 0; i < encoded.Length; i++)
            {
                encoded[i] = EncodeHeight(_heights[i]);
                isDefault &= encoded[i] == flat;
            }

            if (isDefault)
                DeleteIfExists(path);
            else
                Atomically(path, temp => Png.WriteGray16(temp, vertices, vertices, encoded));
        }

        if ((write & LayerFiles.Water) != 0)
            SaveRgba(folder, WaterFile, _water!, vertices, 0u);
        if ((write & LayerFiles.Splat0) != 0 && _splat0 is not null)
            SaveRgba(folder, SplatFile(0), _splat0, cells, 0x000000FFu);
        if ((write & LayerFiles.Splat1) != 0 && _splat1 is not null)
            SaveRgba(folder, SplatFile(1), _splat1, cells, 0u);
        if ((write & LayerFiles.Splat2) != 0 && _splat0 is not null)
        {
            if (_splat2 is not null)
                SaveRgba(folder, SplatFile(2), _splat2, cells, 0u);
            else
                DeleteIfExists(Path.Combine(folder, SplatFile(2))); // no weight in layers 8–11: no file
        }
        if ((write & LayerFiles.Ground) != 0)
        {
            if (_ground is not null)
                SaveRgba(folder, GroundFile, _ground, cells, TerrainGroundMap.Neutral);
            else
                DeleteIfExists(Path.Combine(folder, GroundFile));
        }

        if ((write & LayerFiles.Surface) != 0 && _surface is not null)
            SaveRgba(folder, SurfaceFile, _surface, cells, 0u);
        if ((write & LayerFiles.User) != 0)
            SaveRgba(folder, UserFile, _user!, cells, 0u);
        if ((write & LayerFiles.Foliage0) != 0)
            SaveOptional(folder, FoliageFile(0), _foliage0, cells);
        if ((write & LayerFiles.Foliage1) != 0)
            SaveOptional(folder, FoliageFile(1), _foliage1, cells);
        SaveCarveRecords(folder, everything: write == LayerFiles.All);
        SaveObjects(folder, everything: write == LayerFiles.All);

        _dirty = LayerFiles.None;
        _savedFolder = folder;
        if (LayerFolder is null || !string.Equals(Path.GetFullPath(LayerFolder), folder, StringComparison.Ordinal))
            LayerFolder = folder;
    }

    private static void SaveOptional(string folder, string file, byte[]? pixels, int size)
    {
        if (pixels is null)
            DeleteIfExists(Path.Combine(folder, file));
        else
            SaveRgba(folder, file, pixels, size, 0u); // all zero: no file
    }

    private static void SaveRgba(string folder, string file, byte[] pixels, int size, uint fill)
    {
        var path = Path.Combine(folder, file);
        var isDefault = true;
        for (var i = 0; i < pixels.Length && isDefault; i += 4)
            isDefault = ReadPacked(pixels, i) == fill;
        if (isDefault)
            DeleteIfExists(path);
        else
            Atomically(path, temp => Png.WriteRgba8(temp, size, size, pixels));
    }

    private static void Atomically(string path, Action<string> write)
    {
        var temp = path + ".tmp";
        write(temp);
        File.Move(temp, path, overwrite: true);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) // disk-io: an editor save
            File.Delete(path);
    }

    /// <summary>Its plants are placed when the camera comes near (<see cref="TerrainFoliage.Grow"/>) and not with the ground: for the tiles of a land that has millions of them. Such a terrain is not edited.</summary>
    internal bool GrowsNearby { get; set; }

    /// <summary>The ground of it that was built while a scene loaded, for the first entity that shows it.</summary>
    internal TerrainGround? Prepared { get; set; }

    internal TerrainGround? TakePrepared()
    {
        var ground = Prepared;
        Prepared = null;
        return ground;
    }

    /// <summary>Writes the data and its layers, as the scene at <paramref name="scenePath"/> is saved: to its own files, or for data that has none to <see cref="DefaultFolderFor"/> it.</summary>
    internal void SaveBeside(string scenePath)
    {
        if (!IsExternal)
        {
            var folder = DefaultFolderFor(scenePath);
            SaveLayers(AssetDatabase.Current.ToAbsolutePath(folder));
            ResourceSaver.Save(this, folder + "/" + ResourceFileName);
            LayerFolder = null; // follow the resource path from now on
            return;
        }

        SaveLayers();
        ResourceSaver.Save(this, ResourcePath!);
    }

    /// <summary>The folder a new terrain of scene <paramref name="scenePath"/> saves into: <c>&lt;scene&gt;_terrain/</c> beside it.</summary>
    public static string DefaultFolderFor(string scenePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(scenePath);
        var directory = Path.GetDirectoryName(scenePath) ?? "";
        var folder = Path.GetFileNameWithoutExtension(scenePath) + "_terrain";
        return string.IsNullOrEmpty(directory) ? folder : Path.Combine(directory, folder).Replace('\\', '/');
    }

    // ── Reading ────────────────────────────────────────────────────────────────

    /// <summary>The stored heights, row by row ((N+1)²): the water surface where there is water.</summary>
    public ReadOnlySpan<float> Heights
    {
        get
        {
            EnsureLoaded();
            return _heights;
        }
    }

    /// <summary>
    /// The ground: <see cref="Heights"/> minus the water depth, row by row. Meshes, collision and the height queries use
    /// it.
    /// </summary>
    public ReadOnlySpan<float> BedHeights
    {
        get
        {
            EnsureLoaded();
            return _bed;
        }
    }

    internal float[] BedArray
    {
        get
        {
            EnsureLoaded();
            return _bed!;
        }
    }

    internal ReadOnlySpan<float> ChunkMin => _chunkMin;
    internal ReadOnlySpan<float> ChunkMax => _chunkMax;

    /// <summary>Lowest and highest ground height (the bed) of the whole map.</summary>
    public (float Min, float Max) BedRange
    {
        get
        {
            EnsureLoaded();
            float min = float.MaxValue, max = float.MinValue;
            for (var i = 0; i < _chunkMin.Length; i++)
            {
                min = MathF.Min(min, _chunkMin[i]);
                max = MathF.Max(max, _chunkMax[i]);
            }

            return (min, max);
        }
    }

    /// <summary>Lowest and highest bed height of chunk (<paramref name="cx"/>, <paramref name="cz"/>), edges included.</summary>
    public (float Min, float Max) ChunkHeightRange(int cx, int cz)
    {
        EnsureLoaded();
        var c = cz * ChunksPerSide + cx;
        return (_chunkMin[c], _chunkMax[c]);
    }

    /// <summary>Copies the stored heights of vertex rectangle <paramref name="vertices"/> (row by row) into <paramref name="destination"/>.</summary>
    public void GetHeights(Rect2I vertices, Span<float> destination)
    {
        EnsureLoaded();
        CheckRect(vertices, VerticesPerSide, destination.Length);
        var stride = VerticesPerSide;
        for (var y = 0; y < vertices.Size.Y; y++)
            _heights.AsSpan((vertices.Position.Y + y) * stride + vertices.Position.X, vertices.Size.X)
                .CopyTo(destination.Slice(y * vertices.Size.X, vertices.Size.X));
    }

    /// <summary>
    /// Copies packed RGBA texels (R in the low byte) of <paramref name="layer"/> image <paramref name="image"/>:
    /// <see cref="TerrainLayers.Surface"/> (Realistic splat 0/1/2, Faceted surface), <see cref="TerrainLayers.User"/>
    /// (cells) or <see cref="TerrainLayers.Water"/> (vertices).
    /// </summary>
    public void GetCells(TerrainLayers layer, int image, Rect2I rect, Span<uint> destination)
    {
        EnsureLoaded();
        var (pixels, size, _) = LayerImage(layer, image, write: false);
        CheckRect(rect, size, destination.Length);
        if (pixels is null)
        {
            destination[..rect.Area].Fill(layer == TerrainLayers.Ground ? TerrainGroundMap.Neutral : 0u); // splat map 2 before layers 8–11 hold weight
            return;
        }

        for (var y = 0; y < rect.Size.Y; y++)
            for (var x = 0; x < rect.Size.X; x++)
                destination[y * rect.Size.X + x] = ReadPacked(pixels, ((rect.Position.Y + y) * size + rect.Position.X + x) * 4);
    }

    /// <summary>The weight (0..1) of splat layer <paramref name="layer"/> in cell (<paramref name="u"/>, <paramref name="v"/>), Realistic.</summary>
    public float GetLayerWeight(int layer, int u, int v)
    {
        EnsureLoaded();
        if (_splat0 is null || (uint)layer >= MaxLayers)
            return layer == 0 && _splat0 is null ? 1f : 0f;
        var size = CellsPerSide;
        u = Math.Clamp(u, 0, size - 1);
        v = Math.Clamp(v, 0, size - 1);
        return SplatByte((v * size + u) * 4, layer) / 255f;
    }

    /// <summary>
    /// The strongest splat layer of cell (<paramref name="u"/>, <paramref name="v"/>) (Realistic; ties go to the lower
    /// index), or its surface id (Faceted).
    /// </summary>
    public int GetSurface(int u, int v)
    {
        EnsureLoaded();
        var size = CellsPerSide;
        u = Math.Clamp(u, 0, size - 1);
        v = Math.Clamp(v, 0, size - 1);
        var o = (v * size + u) * 4;
        if (_surface is not null)
            return _surface[o];
        var best = 0;
        var bestWeight = -1;
        var layers = _splat2 is null ? BaseLayers : MaxLayers; // layers 8–11 are zero without the third map
        for (var layer = 0; layer < layers; layer++)
        {
            int w = SplatByte(o, layer);
            if (w > bestWeight)
            {
                bestWeight = w;
                best = layer;
            }
        }

        return best;
    }

    /// <summary>User channel <paramref name="channel"/> (0..3) of cell (<paramref name="u"/>, <paramref name="v"/>).</summary>
    public byte GetUserChannel(int channel, int u, int v)
    {
        EnsureLoaded();
        var size = CellsPerSide;
        u = Math.Clamp(u, 0, size - 1);
        v = Math.Clamp(v, 0, size - 1);
        return _user![(v * size + u) * 4 + (channel & 3)];
    }

    /// <summary>The water depth fraction (0..1) of vertex (<paramref name="i"/>, <paramref name="j"/>).</summary>
    public float GetWaterFraction(int i, int j)
    {
        EnsureLoaded();
        return _water![(j * VerticesPerSide + i) * 4] / 255f;
    }

    internal byte[] WaterPixels
    {
        get
        {
            EnsureLoaded();
            return _water!;
        }
    }

    /// <summary>
    /// Splat weight map <paramref name="image"/> (0: layers 0–3 in RGBA, 1: layers 4–7, 2: layers 8–11) as a linear,
    /// unmipmapped, bilinear, clamped texture (one texel per cell, texel centres at cell centres: UV = terrain-local XZ ÷
    /// size). Kept in sync with edits (each edit re-uploads the whole map for now). Map 2 is all zero until layers 8–11
    /// hold weight. Realistic only.
    /// </summary>
    public Texture2D GetSplatTexture(int image)
    {
        if ((uint)image > 2)
            throw new ArgumentOutOfRangeException(nameof(image), image, "Splat images are 0, 1 and 2.");
        EnsureLoaded();
        RequireRealistic();
        return _splatTextures[image] ??= Texture2D.FromPixels(CellsPerSide, CellsPerSide,
            SplatPixels(image, allocate: false) ?? new byte[CellsPerSide * CellsPerSide * 4], SplatTextureSettings);
    }

    /// <summary>
    /// The Faceted surface map (one texel per cell, R = surface id) as a linear, unmipmapped, nearest, clamped texture
    /// (texel centres at cell centres: UV = terrain-local XZ ÷ size): what <see cref="TerrainMaterial3D"/> reads. Kept in
    /// sync with edits (each edit re-uploads the map). Faceted only.
    /// </summary>
    public Texture2D GetSurfaceTexture()
    {
        EnsureLoaded();
        if (_surface is null)
            throw new InvalidOperationException("Only Faceted terrains have a surface map; Realistic ones use GetSplatTexture.");
        return _surfaceTexture ??= Texture2D.FromPixels(CellsPerSide, CellsPerSide, _surface, CellTextureSettings);
    }

    /// <summary>The user channels (one texel per cell, RGBA = channels 0–3) as a texture like <see cref="GetSurfaceTexture"/>.</summary>
    public Texture2D GetUserTexture()
    {
        EnsureLoaded();
        return _userTexture ??= Texture2D.FromPixels(CellsPerSide, CellsPerSide, _user!, CellTextureSettings);
    }

    private static readonly TextureImportSettings CellTextureSettings = new()
    {
        ColorSpace = TextureImportColorSpace.Linear,
        Mipmaps = false,
        Filter = TextureFilter.Nearest,
        Wrap = TextureWrap.Clamp,
    };

    /// <summary>
    /// The weight maps in use (<see cref="SplatImageCount"/>) as one texture array (layer i = map i, sampled like
    /// <see cref="GetSplatTexture"/>), with the ground map as layer 3 when there is one: what the splat material binds, one image whatever the map count. A new array when
    /// the map count changes; kept in sync with edits otherwise. Realistic only.
    /// </summary>
    internal Texture2DArray GetSplatArray()
    {
        EnsureLoaded();
        RequireRealistic();
        var count = SplatArrayLayers;
        if (_splatArray is { } array && array.Layers == count)
            return array;
        var cells = CellsPerSide;
        var bytes = cells * cells * 4;
        var pixels = new byte[bytes * count];
        for (var i = 0; i < count; i++)
            ArrayPixels(i)?.CopyTo(pixels, i * bytes);
        return _splatArray = new Texture2DArray(cells, cells, count, pixels, SplatTextureSettings) { ResourceName = "Terrain splat maps" };
    }

    // The ground map is always layer 3, so that the shader knows it by the number of layers.
    private int SplatArrayLayers => _ground is null ? SplatImageCount : 4;

    private byte[]? ArrayPixels(int layer) => layer == 3 ? _ground : SplatPixels(layer, allocate: false);

    private static readonly TextureImportSettings SplatTextureSettings = new()
    {
        ColorSpace = TextureImportColorSpace.Linear,
        Mipmaps = false,
        Filter = TextureFilter.Linear,
        Wrap = TextureWrap.Clamp,
    };

    // ── Writing ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Raised after every write, with the layers and the rectangle written (vertices for height and water, cells for
    /// surface and user). <see cref="Ecs.Terrain"/> rebuilds the touched chunks.
    /// </summary>
    internal event Action<TerrainLayers, Rect2I, bool>? Edited;

    /// <summary>The edit recording the next writes (one at a time).</summary>
    internal TerrainEdit? Recorder { get; set; }

    /// <summary>
    /// Writes heights (row by row) into vertex rectangle <paramref name="vertices"/>, quantised to the 16-bit step and
    /// clamped to the range.
    /// </summary>
    public void SetHeights(Rect2I vertices, ReadOnlySpan<float> heights)
    {
        EnsureLoaded();
        CheckRect(vertices, VerticesPerSide, heights.Length);
        Recorder?.Capture(TerrainLayers.Height, vertices);
        var stride = VerticesPerSide;
        for (var y = 0; y < vertices.Size.Y; y++)
        {
            var row = (vertices.Position.Y + y) * stride + vertices.Position.X;
            for (var x = 0; x < vertices.Size.X; x++)
                _heights![row + x] = QuantizeHeight(heights[y * vertices.Size.X + x]);
        }

        Commit(TerrainLayers.Height, vertices, LayerFiles.Heightmap);
    }

    /// <summary>Sets every height from <paramref name="height"/>(x, z) at the vertices (terrain-local metres).</summary>
    public void SetHeightsFrom(Func<float, float, float> height)
    {
        ArgumentNullException.ThrowIfNull(height);
        EnsureLoaded();
        var all = new Rect2I(0, 0, VerticesPerSide, VerticesPerSide);
        Recorder?.Capture(TerrainLayers.Height, all);
        var stride = VerticesPerSide;
        for (var j = 0; j < stride; j++)
            for (var i = 0; i < stride; i++)
                _heights![j * stride + i] = QuantizeHeight(height(i * VertexSpacing, j * VertexSpacing));
        Commit(TerrainLayers.Height, all, LayerFiles.Heightmap);
    }

    /// <summary>
    /// Writes splat weights into cell rectangle <paramref name="cells"/>, cell by cell (row by row), the same number for
    /// every cell: 1 to <see cref="MaxLayers"/>, for layers 0 up (later layers get 0). <c>weights.Length</c> is that
    /// number times the cell count: eight per cell (layers 0–7) as before, nine with a ninth layer, twelve for all. Any
    /// non-negative scale; each cell is normalised to sum 255 over all its layers (all zero: layer 0). Realistic only.
    /// </summary>
    public void SetWeights(Rect2I cells, ReadOnlySpan<float> weights)
    {
        EnsureLoaded();
        RequireRealistic();
        var area = cells.Size.X > 0 && cells.Size.Y > 0 ? cells.Area : 0;
        var perCell = area > 0 ? weights.Length / area : 0;
        if (perCell is < 1 or > MaxLayers || weights.Length != area * perCell)
            throw new ArgumentException(
                $"Expected 1 to {MaxLayers} weights per cell ({area} cells: a multiple of {area} up to {area * MaxLayers}), got {weights.Length}.",
                nameof(weights));
        CheckRect(cells, CellsPerSide, area);
        Recorder?.Capture(TerrainLayers.Surface, cells);
        Span<float> cell = stackalloc float[MaxLayers];
        Span<byte> normalised = stackalloc byte[MaxLayers];
        var size = CellsPerSide;
        for (var y = 0; y < cells.Size.Y; y++)
            for (var x = 0; x < cells.Size.X; x++)
            {
                cell.Clear();
                weights.Slice((y * cells.Size.X + x) * perCell, perCell).CopyTo(cell);
                NormalizeCell(cell, normalised);
                StoreWeights(((cells.Position.Y + y) * size + cells.Position.X + x) * 4, normalised);
            }

        Commit(TerrainLayers.Surface, cells, SplatFiles);
    }

    /// <summary>Sets every cell's splat weights from <paramref name="weights"/> at the cell centres (terrain-local metres). Realistic only.</summary>
    public void SetWeightsFrom(TerrainWeightGenerator weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        EnsureLoaded();
        RequireRealistic();
        var size = CellsPerSide;
        var all = new Rect2I(0, 0, size, size);
        Recorder?.Capture(TerrainLayers.Surface, all);
        Span<float> raw = stackalloc float[MaxLayers];
        Span<byte> normalised = stackalloc byte[MaxLayers];
        for (var v = 0; v < size; v++)
            for (var u = 0; u < size; u++)
            {
                raw.Clear();
                weights((u + 0.5f) * CellSize, (v + 0.5f) * CellSize, raw);
                NormalizeCell(raw, normalised);
                StoreWeights((v * size + u) * 4, normalised);
            }

        Commit(TerrainLayers.Surface, all, SplatFiles);
    }

    /// <summary>
    /// Paints splat layer <paramref name="layer"/> (Realistic) or surface id <paramref name="layer"/> (Faceted) over
    /// the cells whose centre is within <paramref name="radius"/> of <paramref name="centerXZ"/> (terrain-local metres).
    /// Realistic: the layer's weight moves toward 1 by <paramref name="strength"/> and the others scale to keep the sum
    /// at 255. Faceted: cells take the id (strength ignored).
    /// </summary>
    public void PaintSurface(Vector2 centerXZ, float radius, int layer, float strength = 1f)
    {
        EnsureLoaded();
        var size = CellsPerSide;
        var cell = CellSize;
        var u0 = Math.Clamp((int)MathF.Floor((centerXZ.X - radius) / cell), 0, size - 1);
        var v0 = Math.Clamp((int)MathF.Floor((centerXZ.Y - radius) / cell), 0, size - 1);
        var u1 = Math.Clamp((int)MathF.Floor((centerXZ.X + radius) / cell), 0, size - 1);
        var v1 = Math.Clamp((int)MathF.Floor((centerXZ.Y + radius) / cell), 0, size - 1);
        var rect = new Rect2I(u0, v0, u1 - u0 + 1, v1 - v0 + 1);
        Recorder?.Capture(TerrainLayers.Surface, rect);
        strength = Math.Clamp(strength, 0f, 1f);
        Span<float> weights = stackalloc float[MaxLayers];
        Span<byte> normalised = stackalloc byte[MaxLayers];
        var r2 = radius * radius;
        for (var v = v0; v <= v1; v++)
            for (var u = u0; u <= u1; u++)
            {
                var dx = (u + 0.5f) * cell - centerXZ.X;
                var dz = (v + 0.5f) * cell - centerXZ.Y;
                if (dx * dx + dz * dz > r2)
                    continue;
                var o = (v * size + u) * 4;
                if (_surface is not null)
                {
                    _surface[o] = (byte)Math.Clamp(layer, 0, 255);
                    continue;
                }

                if ((uint)layer >= MaxLayers)
                    throw new ArgumentOutOfRangeException(nameof(layer), layer, "Realistic terrains have layers 0–11.");
                for (var l = 0; l < MaxLayers; l++)
                {
                    var w = SplatByte(o, l) / 255f;
                    weights[l] = l == layer ? w + (1f - w) * strength : w * (1f - strength);
                }

                NormalizeCell(weights, normalised);
                StoreWeights(o, normalised);
            }

        Commit(TerrainLayers.Surface, rect, _surface is not null ? LayerFiles.Surface : SplatFiles);
    }

    /// <summary>
    /// Writes packed RGBA texels (R in the low byte) into <paramref name="layer"/> image <paramref name="image"/> (see
    /// <see cref="GetCells"/>). Splat texels are written as given (keep each cell's weights summing to 255).
    /// </summary>
    public void SetCells(TerrainLayers layer, int image, Rect2I rect, ReadOnlySpan<uint> source)
    {
        EnsureLoaded();
        var (_, size, file) = LayerImage(layer, image, write: false);
        CheckRect(rect, size, source.Length);
        Recorder?.Capture(layer, rect);
        var pixels = LayerImage(layer, image, write: true).Pixels!;
        for (var y = 0; y < rect.Size.Y; y++)
            for (var x = 0; x < rect.Size.X; x++)
                WritePacked(pixels, ((rect.Position.Y + y) * size + rect.Position.X + x) * 4, source[y * rect.Size.X + x]);
        Commit(layer, rect, file);
    }

    /// <summary>Writes water depths in metres (row by row, 0..<see cref="MaxWaterDepth"/>) into vertex rectangle <paramref name="vertices"/>.</summary>
    public void SetWaterDepth(Rect2I vertices, ReadOnlySpan<float> depthMeters)
    {
        EnsureLoaded();
        CheckRect(vertices, VerticesPerSide, depthMeters.Length);
        Recorder?.Capture(TerrainLayers.Water, vertices);
        var stride = VerticesPerSide;
        for (var y = 0; y < vertices.Size.Y; y++)
            for (var x = 0; x < vertices.Size.X; x++)
                _water![((vertices.Position.Y + y) * stride + vertices.Position.X + x) * 4] = EncodeWater(depthMeters[y * vertices.Size.X + x]);
        Commit(TerrainLayers.Water, vertices, LayerFiles.Water);
    }

    /// <summary>Sets every vertex's water depth from <paramref name="depth"/>(x, z) in metres (terrain-local).</summary>
    public void SetWaterDepthFrom(Func<float, float, float> depth)
    {
        ArgumentNullException.ThrowIfNull(depth);
        EnsureLoaded();
        var stride = VerticesPerSide;
        var all = new Rect2I(0, 0, stride, stride);
        Recorder?.Capture(TerrainLayers.Water, all);
        for (var j = 0; j < stride; j++)
            for (var i = 0; i < stride; i++)
                _water![(j * stride + i) * 4] = EncodeWater(depth(i * VertexSpacing, j * VertexSpacing));
        Commit(TerrainLayers.Water, all, LayerFiles.Water);
    }

    private byte EncodeWater(float depth)
    {
        var f = MathF.Round(depth / MaxWaterDepth * 255f);
        return float.IsNaN(f) ? (byte)0 : (byte)Math.Clamp(f, 0f, 255f);
    }

    /// <summary>Writes a recorded tile back (undo/redo): no recording, raised as <c>fromUndo</c>.</summary>
    internal void RestoreTile(TerrainLayers layer, int image, Rect2I rect, float[]? heights, uint[]? texels)
    {
        EnsureLoaded();
        var recorder = Recorder;
        Recorder = null;
        try
        {
            if (layer == TerrainLayers.Height)
            {
                var stride = VerticesPerSide;
                for (var y = 0; y < rect.Size.Y; y++)
                    heights.AsSpan(y * rect.Size.X, rect.Size.X).CopyTo(_heights.AsSpan((rect.Position.Y + y) * stride + rect.Position.X));
                Commit(TerrainLayers.Height, rect, LayerFiles.Heightmap, fromUndo: true);
                return;
            }

            var (current, size, file) = LayerImage(layer, image, write: false);
            if (current is null && texels.AsSpan().IndexOfAnyExcept(0u) < 0)
                return; // zeros into a third splat map that does not exist: nothing changes
            var pixels = LayerImage(layer, image, write: true).Pixels!;
            for (var y = 0; y < rect.Size.Y; y++)
                for (var x = 0; x < rect.Size.X; x++)
                    WritePacked(pixels, ((rect.Position.Y + y) * size + rect.Position.X + x) * 4, texels![y * rect.Size.X + x]);
            Commit(layer, rect, file, fromUndo: true);
        }
        finally
        {
            Recorder = recorder;
        }
    }

    private void Commit(TerrainLayers layer, Rect2I rect, LayerFiles files, bool fromUndo = false)
    {
        if (layer == TerrainLayers.Surface)
            InvalidateChunkLayerMasks(rect);
        if (layer is TerrainLayers.Height or TerrainLayers.Water)
            UpdateBed(rect);
        if (layer == TerrainLayers.Surface)
        {
            SyncSplatTextures(files);
            if (_surfaceTexture is not null && _surface is not null)
                _surfaceTexture.SetPixels(_surface);
        }

        if (layer == TerrainLayers.Ground)
            SyncSplatTextures(files);

        if (layer == TerrainLayers.User && _userTexture is not null)
            _userTexture.SetPixels(_user!);
        _dirty |= files;
        _version++;
        Edited?.Invoke(layer, rect, fromUndo);
        EmitChanged();
    }

    // ── Chunk layer masks (texture streaming, ADR 0302) ─────────────────────────

    private ushort[]? _chunkLayerMasks;
    private bool[]? _chunkLayerMaskStale;

    /// <summary>
    /// The splat layers painted in chunk (<paramref name="chunkX"/>, <paramref name="chunkZ"/>): bit <c>i</c> is set when
    /// layer <c>i</c>'s weight is over <see cref="TextureMipRequest.LayerWeightThreshold"/>/255 in some cell of the chunk.
    /// Made on first use and again after a splat write touches the chunk. Layer 0 alone outside the grid, and on a
    /// Faceted terrain.
    /// </summary>
    internal int ChunkLayerMask(int chunkX, int chunkZ)
    {
        EnsureLoaded();
        var chunks = ChunksPerSide;
        if (_splat0 is null || (uint)chunkX >= (uint)chunks || (uint)chunkZ >= (uint)chunks)
            return 1;
        if (_chunkLayerMasks is null)
        {
            _chunkLayerMasks = new ushort[chunks * chunks];
            _chunkLayerMaskStale = new bool[chunks * chunks];
            Array.Fill(_chunkLayerMaskStale, true);
        }

        var index = chunkZ * chunks + chunkX;
        if (_chunkLayerMaskStale![index])
        {
            _chunkLayerMasks[index] = ComputeChunkLayerMask(chunkX, chunkZ);
            _chunkLayerMaskStale[index] = false;
        }

        return _chunkLayerMasks[index];
    }

    private ushort ComputeChunkLayerMask(int chunkX, int chunkZ)
    {
        var size = CellsPerSide;
        var cellsPerChunk = ChunkQuads * CellsPerQuad;
        var layers = _splat2 is null ? BaseLayers : MaxLayers;
        var full = (1 << layers) - 1;
        var mask = 0;
        for (var v = chunkZ * cellsPerChunk; v < Math.Min((chunkZ + 1) * cellsPerChunk, size); v++)
            for (var u = chunkX * cellsPerChunk; u < Math.Min((chunkX + 1) * cellsPerChunk, size); u++)
            {
                var o = (v * size + u) * 4;
                for (var layer = 0; layer < layers; layer++)
                    if (SplatByte(o, layer) > TextureMipRequest.LayerWeightThreshold)
                        mask |= 1 << layer;
                if (mask == full)
                    return (ushort)mask;
            }

        return (ushort)mask;
    }

    // A splat write over cell rectangle rect: the chunks it touches recompute their masks on next use.
    private void InvalidateChunkLayerMasks(Rect2I rect)
    {
        if (_chunkLayerMaskStale is not { } stale)
            return;
        var chunks = ChunksPerSide;
        var cellsPerChunk = ChunkQuads * CellsPerQuad;
        var x0 = Math.Clamp(rect.Position.X / cellsPerChunk, 0, chunks - 1);
        var z0 = Math.Clamp(rect.Position.Y / cellsPerChunk, 0, chunks - 1);
        var x1 = Math.Clamp((rect.Position.X + rect.Size.X - 1) / cellsPerChunk, 0, chunks - 1);
        var z1 = Math.Clamp((rect.Position.Y + rect.Size.Y - 1) / cellsPerChunk, 0, chunks - 1);
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
                stale[z * chunks + x] = true;
    }

    private void SyncSplatTextures(LayerFiles files)
    {
        for (var image = 0; image < _splatTextures.Length; image++)
            if ((files & SplatFlag(image)) != 0 && _splatTextures[image] is { } texture && SplatPixels(image, allocate: false) is { } pixels)
                texture.SetPixels(pixels);
        if (_splatArray is { } array && array.Layers == SplatArrayLayers) // else GetSplatArray makes a new one
            for (var image = 0; image < array.Layers; image++)
                if ((files & (image == 3 ? LayerFiles.Ground : SplatFlag(image))) != 0 && ArrayPixels(image) is { } layer)
                    array.SetLayerPixels(image, layer);
    }

    private static LayerFiles SplatFlag(int image) => image switch
    {
        0 => LayerFiles.Splat0,
        1 => LayerFiles.Splat1,
        _ => LayerFiles.Splat2,
    };

    /// <summary>The splat files a weight write touches (the third once it exists).</summary>
    private LayerFiles SplatFiles => LayerFiles.Splat0 | LayerFiles.Splat1 | (_splat2 is not null ? LayerFiles.Splat2 : LayerFiles.None);

    /// <summary>Splat map <paramref name="image"/>'s pixels: map 2 is null until layers 8–11 hold weight, unless <paramref name="allocate"/>.</summary>
    private byte[]? SplatPixels(int image, bool allocate) => image switch
    {
        0 => _splat0,
        1 => _splat1,
        _ => allocate ? _splat2 ??= new byte[CellsPerSide * CellsPerSide * 4] : _splat2,
    };

    /// <summary>The weight (0..255) of splat layer <paramref name="layer"/> at texel offset <paramref name="offset"/>; 0 for layers 8–11 without the third map.</summary>
    private byte SplatByte(int offset, int layer) => layer switch
    {
        < 4 => _splat0![offset + layer],
        < 8 => _splat1![offset + layer - 4],
        _ => _splat2 is { } splat2 ? splat2[offset + layer - 8] : (byte)0,
    };

    /// <summary>
    /// A layer image's pixels, size and file. Splat map 2's pixels are null while layers 8–11 hold no weight, unless
    /// <paramref name="write"/> (which makes the map).
    /// </summary>
    private (byte[]? Pixels, int Size, LayerFiles File) LayerImage(TerrainLayers layer, int image, bool write) => layer switch
    {
        TerrainLayers.Surface when _surface is not null && image == 0 => (_surface, CellsPerSide, LayerFiles.Surface),
        TerrainLayers.Surface when _surface is null && image is >= 0 and <= 2 => (SplatPixels(image, write), CellsPerSide, SplatFlag(image)),
        TerrainLayers.Ground when _surface is null && image == 0 => (write ? _ground ??= MakeGround() : _ground, CellsPerSide, LayerFiles.Ground),
        TerrainLayers.User when image == 0 => (_user!, CellsPerSide, LayerFiles.User),
        TerrainLayers.Water when image == 0 => (_water!, VerticesPerSide, LayerFiles.Water),
        TerrainLayers.Foliage when image is 0 or 1 => (FoliagePixels(image, write), CellsPerSide, image == 0 ? LayerFiles.Foliage0 : LayerFiles.Foliage1),
        _ => throw new ArgumentException($"Terrain layer {layer} has no image {image}.", nameof(layer)),
    };

    /// <summary>Writes one cell's <see cref="MaxLayers"/> normalised weights; the third map is made only for weight in layers 8–11.</summary>
    private void StoreWeights(int offset, ReadOnlySpan<byte> weights)
    {
        for (var l = 0; l < 4; l++)
        {
            _splat0![offset + l] = weights[l];
            _splat1![offset + l] = weights[l + 4];
        }

        var upper = weights.Slice(BaseLayers, 4);
        if (_splat2 is null && upper.IndexOfAnyExcept((byte)0) < 0)
            return;
        var splat2 = SplatPixels(2, allocate: true)!;
        for (var l = 0; l < 4; l++)
            splat2[offset + l] = upper[l];
    }

    /// <summary>
    /// <see cref="NormalizeWeights"/> over a cell's <see cref="MaxLayers"/> weights — over the first eight only while
    /// layers 8–11 are zero, so terrains without them round exactly as before those layers existed.
    /// </summary>
    private static void NormalizeCell(ReadOnlySpan<float> weights, Span<byte> result)
    {
        if (weights[BaseLayers..].IndexOfAnyExcept(0f) >= 0)
        {
            NormalizeWeights(weights, result);
            return;
        }

        result.Clear();
        NormalizeWeights(weights[..BaseLayers], result[..BaseLayers]);
    }

    private void RequireRealistic()
    {
        if (Profile != TerrainProfile.Realistic)
            throw new InvalidOperationException("Splat weights belong to the Realistic profile.");
    }

    /// <summary>
    /// Scales <paramref name="weights"/> to bytes summing to exactly 255 (largest remainders get the rounding); all zero
    /// (or invalid) gives layer 0.
    /// </summary>
    public static void NormalizeWeights(ReadOnlySpan<float> weights, Span<byte> result)
    {
        var total = 0f;
        for (var l = 0; l < weights.Length; l++)
            if (weights[l] > 0f && float.IsFinite(weights[l]))
                total += weights[l];
        result.Clear();
        if (!(total > 0f))
        {
            result[0] = 255;
            return;
        }

        Span<float> remainders = stackalloc float[weights.Length];
        var sum = 0;
        for (var l = 0; l < weights.Length; l++)
        {
            var w = weights[l] > 0f && float.IsFinite(weights[l]) ? weights[l] / total * 255f : 0f;
            var whole = (int)MathF.Floor(w);
            result[l] = (byte)whole;
            remainders[l] = w - whole;
            sum += whole;
        }

        for (; sum < 255; sum++)
        {
            var best = 0;
            for (var l = 1; l < weights.Length; l++)
                if (remainders[l] > remainders[best])
                    best = l;
            result[best]++;
            remainders[best] = -1f;
        }
    }

    private void UpdateBed(Rect2I vertices)
    {
        var stride = VerticesPerSide;
        var depth = MaxWaterDepth / 255f;
        var x1 = Math.Min(vertices.End.X, stride);
        var y1 = Math.Min(vertices.End.Y, stride);
        for (var j = Math.Max(vertices.Position.Y, 0); j < y1; j++)
            for (var i = Math.Max(vertices.Position.X, 0); i < x1; i++)
            {
                var k = j * stride + i;
                _bed![k] = _heights![k] - _water![k * 4] * depth;
            }

        // Chunk ranges (edge vertices belong to both chunks).
        var q = ChunkQuads;
        var chunks = ChunksPerSide;
        var cx0 = Math.Max(0, (vertices.Position.X - 1) / q);
        var cz0 = Math.Max(0, (vertices.Position.Y - 1) / q);
        var cx1 = Math.Min(chunks - 1, (x1 - 1) / q);
        var cz1 = Math.Min(chunks - 1, (y1 - 1) / q);
        for (var cz = cz0; cz <= cz1; cz++)
            for (var cx = cx0; cx <= cx1; cx++)
            {
                float min = float.MaxValue, max = float.MinValue;
                for (var j = cz * q; j <= (cz + 1) * q; j++)
                    for (var i = cx * q; i <= (cx + 1) * q; i++)
                    {
                        var h = _bed![j * stride + i];
                        min = MathF.Min(min, h);
                        max = MathF.Max(max, h);
                    }

                _chunkMin[cz * chunks + cx] = min;
                _chunkMax[cz * chunks + cx] = max;
            }
    }

    // ── Carve records (River3D) ────────────────────────────────────────────────

    private readonly Dictionary<string, TerrainCarveRecord?> _carves = new(StringComparer.Ordinal); // null: removed (or no file)
    private readonly HashSet<string> _dirtyCarves = new(StringComparer.Ordinal);

    /// <summary>The original heights carve <paramref name="id"/> replaced (in memory, else read from the layer folder), or null.</summary>
    internal TerrainCarveRecord? GetCarveRecord(string id)
    {
        if (!TerrainCarveRecord.IsValidId(id))
            return null;
        if (_carves.TryGetValue(id, out var record))
            return record;
        var path = LayerFolder is { } folder ? Path.Combine(folder, TerrainCarveRecord.FileName(id)) : null;
        if (path is not null && ContentFiles.Exists(path))
        {
            using var stream = ContentFiles.OpenRead(path);
            record = TerrainCarveRecord.Read(stream, this);
        }

        _carves[id] = record;
        return record;
    }

    /// <summary>Stores (or with null removes) carve <paramref name="id"/>'s record; written or deleted by the next <see cref="SaveLayers"/>.</summary>
    internal void SetCarveRecord(string id, TerrainCarveRecord? record)
    {
        if (!TerrainCarveRecord.IsValidId(id))
            throw new ArgumentException($"'{id}' is not a valid carve id.", nameof(id));
        _carves[id] = record;
        _dirtyCarves.Add(id);
    }

    private void SaveCarveRecords(string folder, bool everything)
    {
        // Moving to a new folder: carry over the records that were never read from the old one.
        if (everything && _savedFolder is { } previous && Directory.Exists(previous) && // disk-io: an editor save
            !string.Equals(Path.GetFullPath(previous), folder, StringComparison.Ordinal))
        {
            foreach (var path in Directory.EnumerateFiles(previous, "carve_*.json")) // disk-io: an editor save
            {
                var id = Path.GetFileNameWithoutExtension(path)["carve_".Length..];
                if (TerrainCarveRecord.IsValidId(id) && !_carves.ContainsKey(id))
                    File.Copy(path, Path.Combine(folder, TerrainCarveRecord.FileName(id)), overwrite: true);
            }
        }

        foreach (var (id, record) in _carves)
        {
            if (!everything && !_dirtyCarves.Contains(id))
                continue;
            var path = Path.Combine(folder, TerrainCarveRecord.FileName(id));
            if (record is null)
            {
                DeleteIfExists(path);
                continue;
            }

            Atomically(path, temp =>
            {
                using var stream = File.Create(temp);
                record.Write(stream, this);
            });
        }

        _dirtyCarves.Clear();
    }

    private static void CheckRect(Rect2I rect, int size, int length)
    {
        if (rect.Position.X < 0 || rect.Position.Y < 0 || rect.Size.X < 0 || rect.Size.Y < 0 ||
            rect.End.X > size || rect.End.Y > size)
            throw new ArgumentOutOfRangeException(nameof(rect), rect, $"Rectangle is outside the {size}×{size} layer.");
        if (length != rect.Area)
            throw new ArgumentException($"Expected {rect.Area} values for a {rect.Size.X}×{rect.Size.Y} rectangle, got {length}.");
    }

    internal static uint ReadPacked(byte[] pixels, int offset) =>
        pixels[offset] | (uint)pixels[offset + 1] << 8 | (uint)pixels[offset + 2] << 16 | (uint)pixels[offset + 3] << 24;

    internal static void WritePacked(byte[] pixels, int offset, uint value)
    {
        pixels[offset] = (byte)value;
        pixels[offset + 1] = (byte)(value >> 8);
        pixels[offset + 2] = (byte)(value >> 16);
        pixels[offset + 3] = (byte)(value >> 24);
    }
}
