using System.Diagnostics;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// G3.12: a 3D navigation mesh region (Godot's <c>NavigationRegion3D</c>): puts its <see cref="NavigationMesh"/>, placed by
/// the node's global transform, on the <see cref="NavigationMap3D"/> of its viewport's <see cref="World3D"/>. Paths run
/// inside one region (regions are not joined to each other yet). <see cref="Bake"/> fills the mesh from the scene with
/// Recast (DotRecast). Any change — the mesh, a move, a setting — applies at the map's next sync and makes agents repath.
/// </summary>
[EditorIcon("vector-triangle", Family = EditorIconFamily.Space3D)]
public class NavigationRegion3D : Node3D
{
    private NavigationMesh? _mesh;
    private NavigationMap3D? _map;
    private bool _settingsChanged; // Enabled or the layers: which queries use the region

    public NavigationRegion3D() => Part = new MapMesh3D { Node = this };

    /// <summary>The navigation mesh (region-local metres).</summary>
    [Export]
    public NavigationMesh? NavigationMesh
    {
        get => _mesh;
        set
        {
            if (ReferenceEquals(value, _mesh))
                return;
            if (_mesh is not null && IsInsideTree)
                _mesh.Changed -= OnMeshChanged;
            _mesh = value;
            if (_mesh is not null && IsInsideTree)
                _mesh.Changed += OnMeshChanged;
            OnMeshChanged();
            NavigationMeshChanged?.Invoke();
        }
    }

    [Export]
    public bool Enabled
    {
        get => Part.Enabled;
        set
        {
            if (value == Part.Enabled)
                return;
            Part.Enabled = value;
            _settingsChanged = true;
            _map?.MarkDirty();
        }
    }

    /// <summary>The navigation layers the region is on.</summary>
    [Export(Flags = true)]
    public uint NavigationLayers
    {
        get => Part.Layers;
        set
        {
            if (value == Part.Layers)
                return;
            Part.Layers = value;
            _settingsChanged = true;
            _map?.MarkDirty();
        }
    }

    /// <summary>The navigation mesh resource was replaced.</summary>
    [Signal] public event Action? NavigationMeshChanged;

    /// <summary>A <see cref="Bake"/> finished (successfully or not).</summary>
    [Signal] public event Action? BakeFinished;

    public NavigationMap3D? Map => _map;

    /// <summary>How long the last bake took (milliseconds).</summary>
    public double LastBakeMilliseconds { get; private set; }

    /// <summary>The region as the map has it.</summary>
    internal MapMesh3D Part { get; }

    /// <summary>Bakes the navigation mesh from the scene (created when missing). Returns false (and logs) on failure.</summary>
    public bool Bake()
    {
        _mesh ??= NavigationMesh = new NavigationMesh();
        var baked = BakeData(out var error);
        if (baked is not { } data)
        {
            Log.Warning($"[Navigation] '{Name}' was not baked: {error}.");
            BakeFinished?.Invoke();
            return false;
        }

        _mesh!.SetBaked(data.Vertices, data.Polygons, data.DetourData);
        BakeFinished?.Invoke();
        return true;
    }

    /// <summary>What a bake would produce, without changing the resource (the editor's undoable bake).</summary>
    public (Vector3[] Vertices, int[][] Polygons, string DetourData)? BakeData(out string? error)
    {
        if (_mesh is null)
        {
            error = "the region has no navigation mesh";
            return null;
        }

        if (!IsInsideTree && _mesh.SourceGeometryMode != NavigationSourceGeometryMode.RootNodeChildren)
        {
            error = "the region is not in the tree (the group modes read the tree's groups)";
            return null;
        }

        using var scope = NavigationMarkers.Bake.Auto();
        var started = Stopwatch.GetTimestamp();
        var ok = RecastBaker.Bake(this, _mesh, out var vertices, out var polygons, out var detour, out error);
        LastBakeMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return ok ? (vertices, polygons, detour) : null;
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        if (_mesh is not null)
            _mesh.Changed += OnMeshChanged;
        _map = NavigationServer3D.For(Tree!).MapOf(this);
        _map.AddMeshRegion(this);
    }

    protected override void OnExitTree()
    {
        if (_mesh is not null)
            _mesh.Changed -= OnMeshChanged;
        _map?.RemoveMeshRegion(this);
        _map = null;
        base.OnExitTree();
    }

    // The map's sync: returns whether anything changed.
    internal bool ApplyPending()
    {
        var changed = _settingsChanged;
        _settingsChanged = false;
        return Part.Apply(_mesh, GlobalTransform) | changed;
    }

    private void OnMeshChanged() => _map?.MarkDirty();
}
