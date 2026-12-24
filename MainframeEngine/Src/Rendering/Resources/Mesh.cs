using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Geometry made of one or more <see cref="MeshSurface"/>s (submeshes), each with its own default material
/// (Godot's <c>Mesh</c>). Drawn by <see cref="Ecs.MeshInstance"/>; the render server uploads it once (device-local
/// vertex + index buffers) and shares it between every instance.
/// </summary>
/// <remarks>
/// <see cref="Version"/> changes whenever the geometry or a surface material changes; the renderer re-uploads
/// on the next frame. Subclasses: <see cref="ArrayMesh"/> (explicit surfaces, imported models) and the
/// <see cref="PrimitiveMesh"/> generators (<see cref="BoxMesh"/>, <see cref="SphereMesh"/>, ...).
/// </remarks>
[EditorIcon("vector-triangle")]
public abstract class Mesh : Resource
{
    private int _version = 1;
    private int _boundsVersion;
    private Aabb _bounds = Aabb.Empty;

    /// <summary>For a chunk of a terrain: whose maps a terrain material draws it with (ADR 0296).</summary>
    internal TerrainData? Ground { get; init; }

    /// <summary>Which chunk of <see cref="Ground"/> it is.</summary>
    internal Vector2I GroundChunk { get; init; }

    /// <summary>Number of surfaces (submeshes).</summary>
    public abstract int SurfaceCount { get; }

    /// <summary>Surface <paramref name="index"/> (0 .. <see cref="SurfaceCount"/> - 1).</summary>
    public abstract MeshSurface GetSurface(int index);

    /// <summary>The default material of surface <paramref name="index"/> (null: the engine default).</summary>
    public virtual Material? GetSurfaceMaterial(int index) => GetSurface(index).Material;

    /// <summary>Changes whenever the mesh content changes (geometry, surface list, surface materials).</summary>
    public virtual int Version => _version;

    /// <summary>In place of the bounds of the vertices, for a shader that moves them.</summary>
    internal Aabb? CustomBounds
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Invalidate();
        }
    }

    /// <summary>Bounds of every surface in mesh space.</summary>
    public Aabb Bounds
    {
        get
        {
            var version = Version;
            if (_boundsVersion != version)
            {
                var bounds = Aabb.Empty;
                for (var i = 0; i < SurfaceCount; i++)
                    bounds = bounds.Merge(GetSurface(i).Bounds);
                _bounds = CustomBounds ?? bounds;
                _boundsVersion = version;
            }

            return _bounds;
        }
    }

    /// <summary>True when any surface has skinning weights (<see cref="MeshSurface.IsSkinned"/>).</summary>
    public bool IsSkinned
    {
        get
        {
            for (var i = 0; i < SurfaceCount; i++)
                if (GetSurface(i).IsSkinned)
                    return true;
            return false;
        }
    }

    /// <summary>Total vertex count of every surface.</summary>
    public int VertexCount
    {
        get
        {
            var count = 0;
            for (var i = 0; i < SurfaceCount; i++)
                count += GetSurface(i).VertexCount;
            return count;
        }
    }

    /// <summary>Marks the content changed (bumps <see cref="Version"/> and raises <see cref="Resource.Changed"/>).</summary>
    protected void Invalidate()
    {
        _version++;
        EmitChanged();
    }
}

/// <summary>
/// One submesh: indexed triangles with per-vertex position, normal and UV, and the material it is drawn with
/// unless an instance overrides it. Stored as plain arrays so meshes serialize as inline resources.
/// </summary>
/// <remarks>
/// Assign whole arrays (the setters bump <see cref="Version"/>); after editing an array in place call
/// <see cref="NotifyChanged"/>. Missing normals are generated (smooth, area-weighted) and missing UVs are zero
/// when the surface is uploaded.
/// </remarks>
[EditorIcon("polygon")]
public sealed class MeshSurface : Resource
{
    private Vector3[] _positions = [];
    private Vector3[] _normals = [];
    private Vector2[] _uvs = [];
    private int[] _indices = [];
    private Vector4[] _colors = [];
    private Vector4[] _custom0 = [];
    private Vector4[] _custom1 = [];
    private Vector4[] _custom2 = [];
    private int[] _joints = [];
    private Vector4[] _weights = [];
    private Material? _material;
    private int _version = 1;
    private int _boundsVersion;
    private Aabb _bounds = Aabb.Empty;

    /// <summary>For a chunk of a terrain: whose maps a terrain material draws it with (ADR 0296).</summary>
    internal TerrainData? Ground { get; init; }

    /// <summary>Which chunk of <see cref="Ground"/> it is.</summary>
    internal Vector2I GroundChunk { get; init; }

    public MeshSurface()
    {
    }

    public MeshSurface(Vector3[] positions, Vector3[] normals, Vector2[] uvs, int[] indices, Material? material = null)
    {
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _normals = normals ?? throw new ArgumentNullException(nameof(normals));
        _uvs = uvs ?? throw new ArgumentNullException(nameof(uvs));
        _indices = indices ?? throw new ArgumentNullException(nameof(indices));
        _material = material;
    }

    [Export]
    public Vector3[] Positions { get => _positions; set { _positions = value ?? []; Touch(); } }

    /// <summary>Unit normals, one per position (empty: generated on upload).</summary>
    [Export]
    public Vector3[] Normals { get => _normals; set { _normals = value ?? []; Touch(); } }

    /// <summary>Texture coordinates, one per position, origin top-left (empty: all zero).</summary>
    [Export]
    public Vector2[] UVs { get => _uvs; set { _uvs = value ?? []; Touch(); } }

    /// <summary>Triangle list, counter-clockwise front faces (three indices per triangle).</summary>
    [Export]
    public int[] Indices { get => _indices; set { _indices = value ?? []; Touch(); } }

    /// <summary>
    /// Optional per-vertex colours (Godot's <c>ARRAY_COLOR</c>): RGBA 0..1, sRGB-authored, one per position (empty:
    /// none). Stored as RGBA8 in the second vertex stream; lit materials multiply their albedo by it.
    /// </summary>
    [Export]
    public Vector4[] Colors { get => _colors; set { _colors = value ?? []; Touch(); } }

    /// <summary>
    /// Optional per-vertex custom data (Godot's <c>ARRAY_CUSTOM0</c>), one per position (empty: none). Foliage reads
    /// x = wind weight, y = branch level / 4 (1 = leaf), z = wind phase 0..1, w = ambient occlusion.
    /// </summary>
    [Export]
    public Vector4[] Custom0 { get => _custom0; set { _custom0 = value ?? []; Touch(); } }

    /// <summary>
    /// Optional per-vertex custom data (Godot's <c>ARRAY_CUSTOM1</c>), one per position (empty: none), stored as RGBA16F in
    /// the wind stream. Foliage's hierarchical wind (ADR 0172) reads the object-space pivot of the vertex's level-1 branch
    /// (xyz) and its stiffness (w; 0 = no hierarchy: the simple wind).
    /// </summary>
    [Export]
    public Vector4[] Custom1 { get => _custom1; set { _custom1 = value ?? []; Touch(); } }

    /// <summary>
    /// Optional per-vertex custom data (Godot's <c>ARRAY_CUSTOM2</c>): foliage's level-2 pivot (xyz) and stiffness (w), with
    /// <see cref="Custom1"/> (RGBA16F).
    /// </summary>
    [Export]
    public Vector4[] Custom2 { get => _custom2; set { _custom2 = value ?? []; Touch(); } }

    /// <summary>
    /// Skinning (Godot's <c>ARRAY_BONES</c>, ADR 0207): four joint indices per vertex (into the instance's <see cref="Skin"/>,
    /// or the skeleton's bones without one), with <see cref="Weights"/>; empty for a static surface.
    /// </summary>
    [Export]
    public int[] Joints { get => _joints; set { _joints = value ?? []; Touch(); } }

    /// <summary>
    /// Skinning weights (Godot's <c>ARRAY_WEIGHTS</c>): one per vertex, the four influences of its <see cref="Joints"/>,
    /// summing to 1 (a vertex with all-zero weights is not skinned); empty for a static surface.
    /// </summary>
    [Export]
    public Vector4[] Weights { get => _weights; set { _weights = value ?? []; Touch(); } }

    /// <summary>True when the surface has <see cref="Joints"/> and <see cref="Weights"/> (a skeleton deforms it).</summary>
    public bool IsSkinned => _weights.Length != 0 && _weights.Length == _positions.Length && _joints.Length == _positions.Length * 4;

    /// <summary>True when the surface has <see cref="Colors"/> or <see cref="Custom0"/> (it uploads the second vertex stream).</summary>
    public bool HasVertexStreams => _colors.Length != 0 || _custom0.Length != 0;

    /// <summary>True when the surface has <see cref="Custom1"/> or <see cref="Custom2"/> (it uploads the wind stream).</summary>
    public bool HasWindStreams => _custom1.Length != 0 || _custom2.Length != 0;

    /// <summary>Material used when the instance has no override (null: the engine default).</summary>
    [Export]
    public Material? Material { get => _material; set { _material = value; Touch(); } }

    /// <summary>
    /// Coarser levels of detail (G6.4), in ascending <see cref="MeshLod.Error"/>; the surface itself is level 0. At most
    /// <see cref="MeshLod.MaxLevels"/> − 1. The renderer picks a level per instance by projected error
    /// (<see cref="Ecs.MeshInstance.LodBias"/>, <c>rendering.meshLodThreshold</c>). Assign a new array (or call
    /// <see cref="NotifyChanged"/>) after changing a level.
    /// </summary>
    [Export]
    public MeshLod[] Lods { get => _lods; set { _lods = value ?? []; Touch(); } }

    private MeshLod[] _lods = [];

    public int VertexCount => _positions.Length;
    public int IndexCount => _indices.Length;

    /// <summary>Changes whenever the surface changes.</summary>
    public int Version => _version;

    /// <summary>Bounds of <see cref="Positions"/>.</summary>
    public Aabb Bounds
    {
        get
        {
            if (_boundsVersion != _version)
            {
                _bounds = Aabb.FromPoints(_positions);
                _boundsVersion = _version;
            }

            return _bounds;
        }
    }

    /// <summary>Call after modifying the arrays in place.</summary>
    public void NotifyChanged() => Touch();

    /// <summary>
    /// Checks the arrays are consistent: indices in range and a multiple of three, normals/UVs empty or one per
    /// position. Throws <see cref="InvalidDataException"/> describing the first problem.
    /// </summary>
    public void Validate()
    {
        if (_indices.Length % 3 != 0)
            throw new InvalidDataException($"Surface has {_indices.Length} indices; triangles need a multiple of 3.");
        if (_normals.Length != 0 && _normals.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_normals.Length} normals for {_positions.Length} positions.");
        if (_uvs.Length != 0 && _uvs.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_uvs.Length} UVs for {_positions.Length} positions.");
        if (_colors.Length != 0 && _colors.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_colors.Length} colours for {_positions.Length} positions.");
        if (_custom0.Length != 0 && _custom0.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_custom0.Length} custom0 values for {_positions.Length} positions.");
        if (_custom1.Length != 0 && _custom1.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_custom1.Length} custom1 values for {_positions.Length} positions.");
        if (_custom2.Length != 0 && _custom2.Length != _positions.Length)
            throw new InvalidDataException($"Surface has {_custom2.Length} custom2 values for {_positions.Length} positions.");
        if ((_joints.Length != 0 || _weights.Length != 0) && !IsSkinned)
            throw new InvalidDataException($"Surface has {_joints.Length} joint indices and {_weights.Length} weights for {_positions.Length} positions (4 joints and one weight vector per vertex).");
        foreach (var joint in _joints)
            if ((uint)joint >= Skin.MaxJoints)
                throw new InvalidDataException($"Surface joint index {joint} is out of range (at most {Skin.MaxJoints} joints).");
        foreach (var index in _indices)
            if ((uint)index >= (uint)_positions.Length)
                throw new InvalidDataException($"Surface index {index} is out of range (vertex count {_positions.Length}).");
        if (_lods.Length >= MeshLod.MaxLevels)
            throw new InvalidDataException($"Surface has {_lods.Length} LOD levels; at most {MeshLod.MaxLevels - 1} besides the surface.");
        var previous = 0f;
        for (var l = 0; l < _lods.Length; l++)
        {
            var lod = _lods[l] ?? throw new InvalidDataException($"Surface LOD {l + 1} is null.");
            if (!(lod.Error >= previous) || !float.IsFinite(lod.Error))
                throw new InvalidDataException($"Surface LOD {l + 1} has error {lod.Error}; errors must be finite and ascending.");
            previous = lod.Error;
            lod.Validate(this, l + 1);
        }
    }

    /// <summary>Writes interleaved <see cref="MeshVertex"/> data (generating missing normals).</summary>
    public void WriteVertices(Span<MeshVertex> destination)
    {
        if (destination.Length < _positions.Length)
            throw new ArgumentException("Destination is smaller than the vertex count.", nameof(destination));

        var normals = _normals;
        if (normals.Length != _positions.Length)
            normals = MeshGeometry.ComputeSmoothNormals(_positions, _indices);
        for (var i = 0; i < _positions.Length; i++)
            destination[i] = new MeshVertex(_positions[i], normals[i], _uvs.Length == _positions.Length ? _uvs[i] : default);
    }

    /// <summary>
    /// Writes the second vertex stream (<see cref="MeshVertexExt"/>): colours as RGBA8 (missing: opaque white) and
    /// custom0 (missing: zero).
    /// </summary>
    public void WriteVertexStreams(Span<MeshVertexExt> destination)
    {
        if (destination.Length < _positions.Length)
            throw new ArgumentException("Destination is smaller than the vertex count.", nameof(destination));
        var colors = _colors.Length == _positions.Length ? _colors : null;
        var custom = _custom0.Length == _positions.Length ? _custom0 : null;
        for (var i = 0; i < _positions.Length; i++)
            destination[i] = new MeshVertexExt(colors is null ? MeshVertexExt.White : MeshVertexExt.PackColor(colors[i]),
                custom is null ? default : custom[i]);
    }

    /// <summary>Writes the wind stream (<see cref="MeshVertexWind"/>): custom1 and custom2 as half floats (missing: zero).</summary>
    public void WriteWindStreams(Span<MeshVertexWind> destination)
    {
        if (destination.Length < _positions.Length)
            throw new ArgumentException("Destination is smaller than the vertex count.", nameof(destination));
        var custom1 = _custom1.Length == _positions.Length ? _custom1 : null;
        var custom2 = _custom2.Length == _positions.Length ? _custom2 : null;
        for (var i = 0; i < _positions.Length; i++)
            destination[i] = new MeshVertexWind(custom1 is null ? default : custom1[i], custom2 is null ? default : custom2[i]);
    }

    /// <summary>
    /// Writes the compute pre-skinning source (<see cref="SkinVertex"/>, ADR 0207): bind-pose position, normal and UV, the
    /// four joints and weights (all zero for a static surface: the pass copies the vertex). Missing normals are generated.
    /// </summary>
    internal void WriteSkinVertices(Span<SkinVertex> destination)
    {
        if (destination.Length < _positions.Length)
            throw new ArgumentException("Destination is smaller than the vertex count.", nameof(destination));
        var normals = _normals;
        if (normals.Length != _positions.Length)
            normals = MeshGeometry.ComputeSmoothNormals(_positions, _indices);
        var skinned = IsSkinned;
        for (var i = 0; i < _positions.Length; i++)
        {
            var uv = _uvs.Length == _positions.Length ? _uvs[i] : default;
            destination[i] = skinned
                ? new SkinVertex(_positions[i], normals[i], uv, _joints[i * 4], _joints[i * 4 + 1], _joints[i * 4 + 2], _joints[i * 4 + 3], _weights[i])
                : new SkinVertex(_positions[i], normals[i], uv, 0, 0, 0, 0, Vector4.Zero);
        }
    }

    private void Touch()
    {
        _version++;
        EmitChanged();
    }
}

/// <summary>
/// One coarser level of detail of a <see cref="MeshSurface"/> (G6.4): a triangle list over the surface's own vertices
/// (Godot's index-only LODs), or over its own <see cref="Geometry"/> (authored LODs from a model file). Drawn with the
/// surface's material.
/// </summary>
[EditorIcon("stairs-down")]
public sealed class MeshLod : Resource
{
    /// <summary>Levels a surface can have, the surface itself included (3 bits of the draw sort key).</summary>
    public const int MaxLevels = 8;

    private float _error;
    private int[] _indices = [];
    private MeshSurface? _geometry;

    public MeshLod()
    {
    }

    public MeshLod(float error, int[] indices)
    {
        _error = error;
        _indices = indices ?? throw new ArgumentNullException(nameof(indices));
    }

    public MeshLod(float error, MeshSurface geometry)
    {
        _error = error;
        _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
    }

    /// <summary>
    /// The geometric error of this level in mesh units: how far, at most, it strays from the surface. The renderer draws
    /// it while that error projects to at most <c>rendering.meshLodThreshold</c> pixels.
    /// </summary>
    [Export]
    public float Error { get => _error; set { _error = value; EmitChanged(); } }

    /// <summary>Triangle list into the surface's vertices (ignored when <see cref="Geometry"/> is set).</summary>
    [Export]
    public int[] Indices { get => _indices; set { _indices = value ?? []; EmitChanged(); } }

    /// <summary>The level's own vertices and indices (authored LODs), or null to index the surface's vertices.</summary>
    [Export]
    public MeshSurface? Geometry { get => _geometry; set { _geometry = value; EmitChanged(); } }

    /// <summary>Indices drawn: the geometry's when it has its own, else <see cref="Indices"/>.</summary>
    public int IndexCount => _geometry?.IndexCount ?? _indices.Length;

    internal void Validate(MeshSurface surface, int level)
    {
        if (_geometry is { } geometry)
        {
            if (geometry.Lods.Length != 0)
                throw new InvalidDataException($"Surface LOD {level}'s geometry has LODs of its own.");
            if (geometry.IsSkinned != surface.IsSkinned)
                throw new InvalidDataException($"Surface LOD {level}'s geometry is {(geometry.IsSkinned ? "" : "not ")}skinned and the surface is {(surface.IsSkinned ? "" : "not")}.");
            geometry.Validate();
            return;
        }

        if (_indices.Length % 3 != 0)
            throw new InvalidDataException($"Surface LOD {level} has {_indices.Length} indices; triangles need a multiple of 3.");
        var count = (uint)surface.VertexCount;
        foreach (var index in _indices)
            if ((uint)index >= count)
                throw new InvalidDataException($"Surface LOD {level} index {index} is out of range (vertex count {count}).");
    }
}

/// <summary>
/// A mesh built from explicit <see cref="MeshSurface"/>s (Godot's <c>ArrayMesh</c>): imported models, procedural
/// geometry. Serializes its surfaces inline.
/// </summary>
[EditorIcon("vector-triangle")]
public sealed class ArrayMesh : Mesh
{
    private List<MeshSurface> _surfaces = [];
    private int[] _seenSurfaceVersions = [];

    /// <summary>The surfaces. Use <see cref="AddSurface"/>/<see cref="ClearSurfaces"/>, or assign a new list.</summary>
    [Export]
    public List<MeshSurface> Surfaces
    {
        get => _surfaces;
        set
        {
            _surfaces = value ?? [];
            Invalidate();
        }
    }

    public override int SurfaceCount => _surfaces.Count;

    public override MeshSurface GetSurface(int index) => _surfaces[index];

    /// <summary>Content version: bumped by the mesh's own changes and whenever a surface's version moves.</summary>
    public override int Version
    {
        get
        {
            var changed = false;
            if (_seenSurfaceVersions.Length != _surfaces.Count)
            {
                _seenSurfaceVersions = new int[_surfaces.Count];
                changed = true;
            }

            for (var i = 0; i < _surfaces.Count; i++)
            {
                var v = _surfaces[i].Version;
                if (_seenSurfaceVersions[i] != v)
                {
                    _seenSurfaceVersions[i] = v;
                    changed = true;
                }
            }

            if (changed)
                Invalidate();
            return base.Version;
        }
    }

    /// <summary>Appends a surface and returns its index.</summary>
    public int AddSurface(MeshSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        _surfaces.Add(surface);
        Invalidate();
        return _surfaces.Count - 1;
    }

    /// <summary>Appends a surface built from arrays and returns its index.</summary>
    public int AddSurface(Vector3[] positions, Vector3[] normals, Vector2[] uvs, int[] indices, Material? material = null) =>
        AddSurface(new MeshSurface(positions, normals, uvs, indices, material));

    public void ClearSurfaces()
    {
        _surfaces.Clear();
        Invalidate();
    }
}
