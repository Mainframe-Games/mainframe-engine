using System.Numerics;

namespace MainframeEngine;

/// <summary>The settings of an <see cref="Ecs.Ocean"/>.</summary>
internal readonly record struct OceanSettings(float BaseSpacing, int PatchQuads, float Extent, float FallbackDepth, float LodBias);

/// <summary>
/// The sea of an <see cref="Ecs.Ocean"/>: a geometry clipmap around a camera, as five multimeshes, and the answers to water queries.
/// </summary>
/// <remarks>
/// <para>Level L of the grid has cells of <see cref="OceanSettings.BaseSpacing"/> × 2ᴸ and is a ring of 4 × <see cref="OceanSettings.PatchQuads"/> cells a side around the
/// level inside it, each level snapped to twice its spacing around the camera. A ring's hole sits at one of four one-cell offsets from its centre (the inner level's snap), so
/// the grid is four ring meshes and one full patch (the first drawn level), each drawn as instances of one <see cref="MultiMesh"/>. There are no skirts (the water is blended
/// without depth writes, so a skirt under a coarser level shows through it, #296): a level morphs into the next towards its outer edge, whose odd vertices sit on the coarser
/// grid's and whose waves are filtered at the coarser cell, so the levels meet without a crack or a step. Levels run until the grid reaches <see cref="OceanSettings.Extent"/>;
/// levels whose cells are under a quarter of a pixel straight below the camera are skipped.</para>
/// <para>Queries answer within ±<see cref="OceanSettings.Extent"/> of the grid's centre: the unfiltered wave height (the render drops waves under a few pixels, a sub-pixel
/// difference), <see cref="OceanSettings.FallbackDepth"/> as the column (the ocean knows no bed) and no flow; inside an <see cref="Ecs.Surf"/>, its simulated water. Where a higher water body overlaps (a lagoon from the terrain's
/// water layer), it wins.</para>
/// </remarks>
internal sealed class OceanSurface : IWaterBody3D
{
    /// <summary>The most levels a grid has.</summary>
    public const int MaxLevels = 24;

    /// <summary>0 = full patch, 1-4 = rings with the hole at (+0|+1, +0|+1) cells.</summary>
    public const int Variants = 5;

    private readonly MultiMesh[] _multimeshes = new MultiMesh[Variants];
    private readonly Transform3D[][] _transforms = new Transform3D[Variants][];
    private readonly int[] _counts = new int[Variants];
    private int _meshQuads;
    private float _meshDepth = float.NaN;
    private Vector2 _centre;
    private int _firstLevel = -1;
    private int _levelCount;

    public OceanSurface()
    {
        for (var v = 0; v < Variants; v++)
        {
            _multimeshes[v] = new MultiMesh { InstanceCount = MaxLevels, VisibleInstanceCount = 0 };
            _transforms[v] = new Transform3D[MaxLevels];
        }
    }

    /// <summary>What a sea without a material is drawn with.</summary>
    public static WaterMaterial3D DefaultMaterial => field ??= CreateDefaultMaterial();

    /// <summary>The material, whose waves the queries follow.</summary>
    public WaterMaterial3D Material { get; set; } = DefaultMaterial;

    public OceanSettings Settings { get; set; }

    /// <summary>Its Y is the sea level.</summary>
    public Transform3D Place { get; set; } = Transform3D.Identity;

    /// <summary>For the time of the shaders, which the waves follow.</summary>
    public SceneTree? Tree { get; set; }

    /// <summary>For the wind.</summary>
    public World3D? World { get; set; }

    /// <summary>The simulated water inside it that it draws; null when there is none.</summary>
    public SurfBody? Surf { get; set; }

    /// <summary>The first level drawn, or −1 before the first update.</summary>
    public int FirstLevel => _firstLevel;

    public int LevelCount => _levelCount;

    public MultiMesh Part(int variant) => _multimeshes[variant];

    /// <summary>
    /// Whether a variant draws anything. An unused one is to be hidden, not emptied: a multimesh drawing 0 instances has no render mesh, and the
    /// renderer would free its GPU mesh and upload it again when the variant comes back.
    /// </summary>
    public bool IsUsed(int variant) => _counts[variant] > 0;

    /// <summary>A new material with the ocean's defaults (the "ocean default" column of docs/worlds/water.md).</summary>
    public static WaterMaterial3D CreateDefaultMaterial() => new()
    {
        ResourceName = "Ocean (default)",
        RefractionEnabled = true,
        WaveHeight = 1.5f,
        WaveDisplacement = true,
        AntiTiling = true,
        MacroVariation = 0.35f,
        SurfFoamDepth = 1.2f,
        RibbonEdgeFoam = false,
    };

    /// <inheritdoc />
    public Aabb WaterBounds
    {
        get
        {
            var y = Place.Origin.Y;
            var c = Centre;
            var (extent, depth) = (Settings.Extent, Settings.FallbackDepth);
            var top = y + MathF.Max(Material.WaveHeight, 0f) * 2f;
            return new Aabb(new Vector3(c.X - extent, y - depth, c.Y - extent), new Vector3(c.X + extent, top, c.Y + extent));
        }
    }

    // Before the first update, where it was put.
    private Vector2 Centre => _firstLevel >= 0 ? _centre : new Vector2(Place.Origin.X, Place.Origin.Z);

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample)
    {
        var c = Centre;
        if (MathF.Abs(position.X - c.X) > Settings.Extent || MathF.Abs(position.Z - c.Y) > Settings.Extent)
        {
            sample = default;
            return false;
        }

        sample = new WaterSample(SurfaceHeightAt(new Vector2(position.X, position.Z)), Settings.FallbackDepth, Vector3.Zero);
        if (Surf is null || Surf.Sample(position, out var simulated) is not (> 0f and var inside))
            return true;
        var share = Math.Clamp(inside / Ecs.Surfs.Blend, 0f, 1f);
        share *= share * (3f - 2f * share); // as it is drawn
        sample = new WaterSample(float.Lerp(sample.SurfaceHeight, simulated.SurfaceHeight, share), float.Lerp(sample.ColumnDepth, simulated.ColumnDepth, share), simulated.Flow * share);
        return share < 1f || simulated.ColumnDepth > 0f;
    }

    /// <summary>The Y of the drawn surface at a place: the sea level when the material does not displace.</summary>
    public float SurfaceHeightAt(Vector2 xz)
    {
        var level = Place.Origin.Y;
        if (!Material.WaveDisplacement || !(Material.WaveHeight > 0f))
            return level;
        return level + OceanWaves.Under(Material, World?.ActiveEnvironment).HeightAt(xz, Tree?.ShaderTime ?? 0.0);
    }

    /// <summary>Moves the grid under a camera: snaps each level, picks each ring's variant, skips levels finer than the pixel and rewrites the instances that changed. 0 B.</summary>
    /// <param name="camera">Where it is; null: around <see cref="Place"/>, with every level.</param>
    /// <param name="fov">Its field of view, in degrees.</param>
    /// <param name="viewHeight">Of the view, in pixels; 0 when it is not known.</param>
    public void Update(Vector3? camera, float fov, float viewHeight)
    {
        var settings = Settings;
        var quads = Math.Clamp(settings.PatchQuads, 4, 128);
        if (quads != _meshQuads || settings.FallbackDepth != _meshDepth)
            BuildMeshes(quads, settings.FallbackDepth);

        var seaLevel = Place.Origin.Y;
        var hasCamera = camera is not null;
        var eye = camera ?? Place.Origin;
        var cells = 4 * quads;
        var spacing = MathF.Max(settings.BaseSpacing, 1e-3f);

        // Levels until the ring's half size reaches the extent.
        var levels = 1;
        while (levels < MaxLevels && cells / 2 * spacing * (1 << (levels - 1)) < settings.Extent)
            levels++;

        // Skip levels whose cells are under a quarter of a pixel straight below the camera.
        var first = 0;
        if (hasCamera && settings.LodBias > 0f)
        {
            var height = viewHeight > 0f ? viewHeight : 1080f;
            var pixel = 2f * MathF.Tan(fov * (MathF.PI / 360f)) / height;
            var below = MathF.Abs(eye.Y - seaLevel) * pixel;
            while (first < levels - 1 && spacing * (1 << first) < 0.25f * settings.LodBias * below)
                first++;
        }

        _firstLevel = first;
        _levelCount = levels;
        Array.Clear(_counts);
        var toLocal = Place.AffineInverse();
        double previousX = 0, previousZ = 0;
        for (var level = first; level < levels; level++)
        {
            double s = spacing * (double)(1L << level);
            var cx = Math.Floor(eye.X / (2 * s)) * 2 * s;
            var cz = Math.Floor(eye.Z / (2 * s)) * 2 * s;
            int variant;
            if (level == first)
            {
                variant = 0;
                _centre = new Vector2((float)cx, (float)cz);
            }
            else
            {
                var ox = (int)Math.Round((previousX - cx) / s); // 0 or 1 cell: where the finer level sits in the hole
                var oz = (int)Math.Round((previousZ - cz) / s);
                variant = 1 + Math.Clamp(ox, 0, 1) + 2 * Math.Clamp(oz, 0, 1);
            }

            previousX = cx;
            previousZ = cz;
            var world = new Transform3D(new Basis(new Vector3((float)s, 0, 0), new Vector3(0, (float)s, 0), new Vector3(0, 0, (float)s)),
                new Vector3((float)cx, seaLevel, (float)cz));
            _transforms[variant][_counts[variant]++] = toLocal * world;
        }

        var outer = spacing * (1 << (levels - 1)) * (cells / 2 + 2);
        var amplitude = MathF.Max(Material.WaveHeight, 0f) * 2f + spacing * (1 << (levels - 1));
        var bounds = new Aabb(new Vector3(-outer, -amplitude, -outer), new Vector3(outer, amplitude, outer));
        var centreLocal = toLocal.TransformPoint(new Vector3(_centre.X, seaLevel, _centre.Y));
        bounds = new Aabb(bounds.Min + centreLocal, bounds.Max + centreLocal);
        for (var v = 0; v < Variants; v++)
        {
            var multimesh = _multimeshes[v];
            var count = _counts[v];
            if (!Same(multimesh.Transforms.AsSpan(0, count), _transforms[v].AsSpan(0, count)))
                multimesh.SetTransforms(_transforms[v].AsSpan(0, count));
            if (count == 0)
                continue;
            multimesh.VisibleInstanceCount = count;
            multimesh.CustomAabb = bounds;
        }
    }

    private static bool Same(ReadOnlySpan<Transform3D> a, ReadOnlySpan<Transform3D> b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
                return false;
        }

        return true;
    }

    private void BuildMeshes(int quads, float depth)
    {
        _meshQuads = quads;
        _meshDepth = depth;
        var cells = 4 * quads;
        _multimeshes[0].Mesh = BuildPatch(cells, -1, -1, depth);
        for (var v = 1; v < Variants; v++)
        {
            var ox = (v - 1) & 1;
            var oz = (v - 1) >> 1;
            _multimeshes[v].Mesh = BuildPatch(cells, cells / 4 + ox, cells / 4 + oz, depth);
        }
    }

    /// <summary>
    /// A patch of <paramref name="cells"/>² unit cells centred on the origin at y = 0, without the
    /// <paramref name="cells"/> / 2 square hole starting at cell (<paramref name="holeX"/>, <paramref name="holeZ"/>)
    /// (−1: no hole). The patch morphs into the next coarser level towards its outer edge (as Crest's lodAlpha): each
    /// vertex's normal is (0, 1 + w, 0), w rising from 0 at a quarter of the way out past the hole's edge to 1 at the
    /// outer edge, and the water vertex shader filters the waves at (1 + w) cells, so the outer edge's waves are the
    /// coarser level's at its hole edge (w = 0 there). The outer edge's odd vertices move onto their even neighbour, a
    /// vertex of the coarser grid (the level is snapped to twice its spacing), so both sides of a seam are the same
    /// vertices displaced by the same waves: no crack, no step, and no skirt to show through the blended water (#296).
    /// </summary>
    internal static ArrayMesh BuildPatch(int cells, int holeX, int holeZ, float column)
    {
        var side = cells + 1;
        var hole = cells / 2;
        var vertexCount = side * side;
        var positions = new Vector3[vertexCount];
        var normals = new Vector3[vertexCount];
        var uvs = new Vector2[vertexCount];
        var custom = new Vector4[vertexCount];
        var half = cells / 2;
        var morphStart = half / 2 + 2f; // past the hole's edge, which is up to a cell off centre
        for (var j = 0; j < side; j++)
        {
            for (var i = 0; i < side; i++)
            {
                var x = i - half;
                var z = j - half;
                var w = Math.Clamp((Math.Max(Math.Abs(x), Math.Abs(z)) - morphStart) / (half - morphStart), 0f, 1f);
                if ((j == 0 || j == cells) && (i & 1) != 0)
                    x--;
                if ((i == 0 || i == cells) && (j & 1) != 0)
                    z--;
                var v = j * side + i;
                positions[v] = new Vector3(x, 0f, z);
                normals[v] = new Vector3(0f, 1f + w, 0f);
                uvs[v] = new Vector2(0.5f, 0f); // no ribbon-edge band
                custom[v] = new Vector4(column, 0f, 0f, 0f);
            }
        }

        var indices = new List<int>(cells * cells * 6);
        for (var j = 0; j < cells; j++)
        {
            for (var i = 0; i < cells; i++)
            {
                if (holeX >= 0 && i >= holeX && i < holeX + hole && j >= holeZ && j < holeZ + hole)
                    continue;
                var a = j * side + i;
                var b = a + 1;
                var c = a + side;
                var d = c + 1;
                // Counter-clockwise seen from above (+Y).
                indices.AddRange([a, c, b, b, c, d]);
            }
        }

        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [.. indices]) { Custom0 = custom });
        return mesh;
    }
}
