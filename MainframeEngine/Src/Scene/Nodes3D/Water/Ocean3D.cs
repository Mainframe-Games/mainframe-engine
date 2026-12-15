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
/// <see cref="MultiMeshInstance3D"/> children that are never saved. Each level's outer edge and each ring's hole edge
/// have a skirt hanging one cell down, facing the camera inside them, which hides the seams where a finer level meets a
/// coarser one. Levels run until the grid reaches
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
    public const int MaxLevels = 24;

    private const int Variants = 5; // 0 = full patch, 1-4 = rings with the hole at (+0|+1, +0|+1) cells

    private static WaterMaterial3D? _defaultMaterial;

    private readonly MultiMesh[] _multimeshes = new MultiMesh[Variants];
    private readonly MultiMeshInstance3D?[] _instances = new MultiMeshInstance3D?[Variants];
    private readonly Transform3D[][] _transforms = new Transform3D[Variants][];
    private readonly int[] _counts = new int[Variants];
    private World3D? _world;
    private int _meshQuads;
    private float _meshDepth = float.NaN;
    private Vector2 _centre;
    private int _firstLevel = -1;
    private int _levelCount;

    public Ocean3D()
    {
        for (var v = 0; v < Variants; v++)
        {
            _multimeshes[v] = new MultiMesh { InstanceCount = MaxLevels, VisibleInstanceCount = 0 };
            _transforms[v] = new Transform3D[MaxLevels];
        }
    }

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
    public static WaterMaterial3D DefaultMaterial => _defaultMaterial ??= CreateDefaultMaterial();

    /// <summary>The first level drawn this frame (finer ones are skipped), or −1 before the grid's first update.</summary>
    public int FirstDrawnLevel => _firstLevel;

    /// <summary>Levels in the grid (drawn or skipped).</summary>
    public int LevelCount => _levelCount;

    /// <summary>The material drawn: <see cref="Material"/> or <see cref="DefaultMaterial"/>.</summary>
    public WaterMaterial3D EffectiveMaterial => Material ?? DefaultMaterial;

    /// <summary>A new material with the ocean's defaults (the "ocean default" column of docs/design/water.md).</summary>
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
            var y = GlobalPosition.Y;
            var c = GridCentre();
            var top = y + MathF.Max(EffectiveMaterial.WaveHeight, 0f) * 2f;
            return new Aabb(new Vector3(c.X - Extent, y - FallbackDepth, c.Y - Extent), new Vector3(c.X + Extent, top, c.Y + Extent));
        }
    }

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample)
    {
        var c = GridCentre();
        if (MathF.Abs(position.X - c.X) > Extent || MathF.Abs(position.Z - c.Y) > Extent)
        {
            sample = default;
            return false;
        }

        sample = new WaterSample(SurfaceHeightAt(new Vector2(position.X, position.Z)), FallbackDepth, Vector3.Zero);
        return true;
    }

    /// <summary>The drawn surface's world Y above world XZ <paramref name="xz"/> (sea level when the material does not displace).</summary>
    public float SurfaceHeightAt(Vector2 xz)
    {
        var level = GlobalPosition.Y;
        var material = EffectiveMaterial;
        if (!material.WaveDisplacement || !(material.WaveHeight > 0f))
            return level;
        var time = Tree?.ShaderTime ?? 0.0;
        return level + OceanWaves.From(material, _world?.Environment).HeightAt(xz, time);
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
        for (var v = 0; v < Variants; v++)
        {
            if (_instances[v] is not null)
                continue;
            _instances[v] = new MultiMeshInstance3D
            {
                Name = v == 0 ? "Patch" : $"Ring{v}",
                Multimesh = _multimeshes[v],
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

    private Vector2 GridCentre()
    {
        if (_firstLevel >= 0)
            return _centre;
        var p = IsInsideTree ? GlobalPosition : Position;
        return new Vector2(p.X, p.Z);
    }

    /// <summary>
    /// Moves the grid under the viewport's active camera: snaps each level, picks each ring's variant, skips levels finer
    /// than the pixel and rewrites the instances that changed. Called every process frame; 0 B.
    /// </summary>
    public void UpdateGrid()
    {
        if (!IsInsideTree)
            return;
        var quads = Math.Clamp(PatchQuads, 4, 128);
        if (quads != _meshQuads || FallbackDepth != _meshDepth)
            BuildMeshes(quads);

        var camera = GetViewport()?.ActiveCamera3D;
        var global = GlobalTransform;
        var seaLevel = global.Origin.Y;
        var eye = camera?.GlobalPosition ?? global.Origin;
        var cells = 4 * quads;
        var spacing = MathF.Max(BaseSpacing, 1e-3f);

        // Levels until the ring's half size reaches the extent.
        var levels = 1;
        while (levels < MaxLevels && cells / 2 * spacing * (1 << (levels - 1)) < Extent)
            levels++;

        // Skip levels whose cells are under a quarter of a pixel straight below the camera.
        var first = 0;
        if (camera is not null && LodBias > 0f)
        {
            var height = GetViewport()?.Size.Y ?? 0f;
            if (!(height > 0f))
                height = 1080f;
            var pixel = 2f * MathF.Tan(camera.Fov * (MathF.PI / 360f)) / height;
            var below = MathF.Abs(eye.Y - seaLevel) * pixel;
            while (first < levels - 1 && spacing * (1 << first) < 0.25f * LodBias * below)
                first++;
        }

        _firstLevel = first;
        _levelCount = levels;
        Array.Clear(_counts);
        var toLocal = global.AffineInverse();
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
        var amplitude = MathF.Max(EffectiveMaterial.WaveHeight, 0f) * 2f + spacing * (1 << (levels - 1));
        var bounds = new Aabb(new Vector3(-outer, -amplitude, -outer), new Vector3(outer, amplitude, outer));
        var centreLocal = toLocal.TransformPoint(new Vector3(_centre.X, seaLevel, _centre.Y));
        bounds = new Aabb(bounds.Min + centreLocal, bounds.Max + centreLocal);
        for (var v = 0; v < Variants; v++)
        {
            var multimesh = _multimeshes[v];
            var count = _counts[v];
            if (!Same(multimesh.Transforms.AsSpan(0, count), _transforms[v].AsSpan(0, count)))
                multimesh.SetTransforms(_transforms[v].AsSpan(0, count));
            // An unused variant is hidden, not emptied: a multimesh drawing 0 instances has no render mesh, and the
            // renderer would free its GPU mesh and upload it again when the variant comes back.
            _instances[v]!.Visible = count > 0;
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

    private void BuildMeshes(int quads)
    {
        _meshQuads = quads;
        _meshDepth = FallbackDepth;
        var cells = 4 * quads;
        _multimeshes[0].Mesh = BuildPatch(cells, -1, -1, FallbackDepth);
        for (var v = 1; v < Variants; v++)
        {
            var ox = (v - 1) & 1;
            var oz = (v - 1) >> 1;
            _multimeshes[v].Mesh = BuildPatch(cells, cells / 4 + ox, cells / 4 + oz, FallbackDepth);
        }
    }

    /// <summary>
    /// A patch of <paramref name="cells"/>² unit cells centred on the origin at y = 0, without the
    /// <paramref name="cells"/> / 2 square hole starting at cell (<paramref name="holeX"/>, <paramref name="holeZ"/>)
    /// (−1: no hole), with one-cell skirts down from its outer edge and from the hole's edge, both facing the centre.
    /// The camera is always inside the finest level, so it sees every seam from the inside: where a coarser ring's
    /// edge stands above the finer level's, the hole's skirt fills the step; the outer skirt closes the horizon.
    /// </summary>
    internal static ArrayMesh BuildPatch(int cells, int holeX, int holeZ, float column)
    {
        var side = cells + 1;
        var hole = cells / 2;
        var outer = 4 * cells;
        var inner = holeX >= 0 ? 4 * hole : 0;
        var vertexCount = side * side + 2 * (outer + inner);
        var positions = new Vector3[vertexCount];
        var normals = new Vector3[vertexCount];
        var uvs = new Vector2[vertexCount];
        var custom = new Vector4[vertexCount];
        var half = cells / 2f;
        for (var j = 0; j < side; j++)
        {
            for (var i = 0; i < side; i++)
                positions[j * side + i] = new Vector3(i - half, 0f, j - half);
        }

        // The outer edge and the hole's, each walked counter-clockwise seen from above (−Z edge along +X, then +X edge,
        // …): a skirt vertex pair (top, one cell below) per edge point.
        var ring = new int[outer + inner];
        Walk(ring.AsSpan(0, outer), side, 0, 0, cells);
        if (inner > 0)
            Walk(ring.AsSpan(outer), side, holeX, holeZ, hole);
        var skirtBase = side * side;
        for (var k = 0; k < ring.Length; k++)
        {
            var top = positions[ring[k]];
            positions[skirtBase + 2 * k] = top;
            positions[skirtBase + 2 * k + 1] = top - Vector3.UnitY;
        }

        for (var v = 0; v < vertexCount; v++)
        {
            normals[v] = Vector3.UnitY;
            uvs[v] = new Vector2(0.5f, 0f); // no ribbon-edge band
            custom[v] = new Vector4(column, 0f, 0f, 0f);
        }

        var indices = new List<int>(cells * cells * 6 + ring.Length * 6);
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

        // Skirt quads between consecutive points of each loop: the walks are counter-clockwise from above, so (top k,
        // bottom k, top k+1) faces into the loop, towards the camera at the grid's centre.
        AddSkirt(indices, skirtBase, 0, outer);
        AddSkirt(indices, skirtBase, outer, inner);

        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [.. indices]) { Custom0 = custom });
        return mesh;
    }

    // The grid points around the square of `size` cells from cell (x, z), counter-clockwise seen from above.
    private static void Walk(Span<int> loop, int side, int x, int z, int size)
    {
        var n = 0;
        for (var i = 0; i < size; i++) loop[n++] = z * side + x + i;
        for (var j = 0; j < size; j++) loop[n++] = (z + j) * side + x + size;
        for (var i = size; i > 0; i--) loop[n++] = (z + size) * side + x + i;
        for (var j = size; j > 0; j--) loop[n++] = (z + j) * side + x;
    }

    private static void AddSkirt(List<int> indices, int skirtBase, int first, int count)
    {
        for (var k = 0; k < count; k++)
        {
            var t0 = skirtBase + 2 * (first + k);
            var b0 = t0 + 1;
            var t1 = skirtBase + 2 * (first + (k + 1) % count);
            var b1 = t1 + 1;
            indices.AddRange([t0, b0, t1, t1, b0, b1]);
        }
    }
}
