using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// G3.11: the navigation of one <see cref="World3D"/>: its <see cref="NavigationGrid3D"/> regions and
/// <see cref="NavigationAgent3D"/>s, with the 2D map's sync points (changes apply after each fixed step, or in the frame's
/// process without one; a sync that changed anything bumps <see cref="IterationId"/>). Grid queries run on the XZ plane
/// with the 2D map's grid code (<see cref="NavigationMap2D.QueryGrid"/>) and are lifted to the grid's height. Main thread.
/// </summary>
public sealed class NavigationMap3D
{
    private readonly List<NavigationGrid3D> _regions = [];
    private readonly List<NavigationGrid3D> _pendingAdd = [];
    private readonly List<NavigationGrid3D> _pendingRemove = [];
    private readonly List<NavigationAgent3D> _agents = [];
    private readonly List<NavigationRegion3D> _meshRegions = [];
    private readonly List<MapGrid> _grids = []; // in use since the last sync: those of nodes, then of entities
    private readonly List<MapMesh3D> _meshes = [];
    private WalkableEntities3D? _entities;
    private bool _dirty;

    internal NavigationMap3D(World3D world)
    {
        World = world;
    }

    public World3D World { get; }

    /// <summary>The viewport whose <see cref="SceneViewport.DebugLines"/> the debug draw writes into.</summary>
    public SceneViewport? Viewport { get; internal set; }

    /// <summary>Bumped by every sync that changed something.</summary>
    public uint IterationId { get; private set; }

    /// <summary>The grid regions in use, in registration order (changes appear after the next sync).</summary>
    public IReadOnlyList<NavigationGrid3D> Regions => _regions;

    /// <summary>G3.12: the navigation mesh regions in the map's world, in registration order.</summary>
    public IReadOnlyList<NavigationRegion3D> MeshRegions => _meshRegions;

    /// <summary>The meshes that paths are searched on, of nodes and of entities.</summary>
    internal List<MapMesh3D> Meshes => _meshes;

    /// <summary>The agents in the map's world.</summary>
    public IReadOnlyList<NavigationAgent3D> Agents => _agents;

    /// <summary>The grids that paths are searched on, of nodes and of entities.</summary>
    internal List<MapGrid> Grids => _grids;

    /// <summary>The entities that are on this map; null for none.</summary>
    internal WalkableEntities3D? Entities
    {
        get => _entities;
        set
        {
            if (ReferenceEquals(value, _entities))
                return;
            _entities = value;
            _partsLeft |= _meshes.Exists(static part => part.Node is null) || _grids.Exists(static part => part.Node is null);
        }
    }

    private bool _partsLeft; // since the last sync

    internal List<NavigationAgent3D> AgentList => _agents;

    internal bool IsEmpty => _regions.Count == 0 && _pendingAdd.Count == 0 && _agents.Count == 0 && _meshRegions.Count == 0;

    /// <summary>Applies pending changes now (tools and tests; the server syncs every tick).</summary>
    public void ForceSync() => Sync();

    internal void MarkDirty() => _dirty = true;

    internal void AddRegion(NavigationGrid3D region)
    {
        _pendingRemove.Remove(region);
        if (!_regions.Contains(region) && !_pendingAdd.Contains(region))
            _pendingAdd.Add(region);
        _dirty = true;
    }

    internal void RemoveRegion(NavigationGrid3D region)
    {
        if (!_pendingAdd.Remove(region) && _regions.Contains(region) && !_pendingRemove.Contains(region))
            _pendingRemove.Add(region);
        _dirty = true;
    }

    internal void AddMeshRegion(NavigationRegion3D region)
    {
        if (!_meshRegions.Contains(region))
            _meshRegions.Add(region);
        _dirty = true;
    }

    internal void RemoveMeshRegion(NavigationRegion3D region)
    {
        if (_meshRegions.Remove(region))
            _partsLeft = true;
    }

    internal void AddAgent(NavigationAgent3D agent)
    {
        if (!_agents.Contains(agent))
            _agents.Add(agent);
    }

    internal void RemoveAgent(NavigationAgent3D agent) => _agents.Remove(agent);

    internal void Sync()
    {
        // Grids follow their node's position: a move (also up or down) is polled here, so it applies in this sync.
        for (var i = 0; i < _regions.Count && !_dirty; i++)
        {
            var region = _regions[i];
            if (!region.IsInsideTree)
                continue;
            var p = region.GlobalPosition;
            if (region.LiveGrid.Offset != new Vector2(p.X, p.Z) || region.PlacedHeight != p.Y)
                _dirty = true;
        }

        for (var i = 0; i < _meshRegions.Count && !_dirty; i++)
            if (_meshRegions[i].GlobalTransform != _meshRegions[i].Part.Runtime.Placed)
                _dirty = true; // a moved navmesh region

        var changed = (_entities?.Update() ?? false) | _partsLeft;
        if (!_dirty && !changed)
            return;
        using var scope = NavigationMarkers.Sync.Auto();
        _dirty = _partsLeft = false;
        for (var i = 0; i < _pendingRemove.Count; i++)
        {
            var region = _pendingRemove[i];
            changed |= _regions.Remove(region);
            region.LeftMap(this);
        }

        _pendingRemove.Clear();
        for (var i = 0; i < _pendingAdd.Count; i++)
        {
            _regions.Add(_pendingAdd[i]);
            changed = true;
        }

        _pendingAdd.Clear();
        for (var i = 0; i < _regions.Count; i++)
            changed |= _regions[i].ApplyPending();
        for (var i = 0; i < _meshRegions.Count; i++)
            changed |= _meshRegions[i].ApplyPending();
        if (!changed)
            return;
        IterationId++;
        _grids.Clear();
        _meshes.Clear();
        foreach (var region in _regions)
            _grids.Add(region.Part);
        foreach (var region in _meshRegions)
            _meshes.Add(region.Part);
        if (_entities is not null)
        {
            _grids.AddRange(_entities.Grids);
            _meshes.AddRange(_entities.Meshes);
        }
    }

    /// <summary>
    /// Finds a path for <paramref name="query"/> into <paramref name="result"/> (reused: allocation-free once its buffers
    /// fit). The region is the first (registration order) on the query's layers whose cells contain the start's XZ; the
    /// grid rules are the 2D map's (a start in a solid cell moves to the nearest walkable cell within two; a target outside
    /// or solid gives a partial path when allowed). Points lie on the grid's plane.
    /// </summary>
    public GridPathStatus QueryPath(in NavigationPathQuery3D query, NavigationPath3D result)
    {
        ArgumentNullException.ThrowIfNull(result);
        using var scope = NavigationMarkers.Query.Auto();
        return Query(query, result, null, 0);
    }

    // On a scratch and a thread's own Detour query; null and 0 are the main thread's. Reads the map only, so workers may run it between
    // syncs (after DetourMesh3D.PrepareThreads).
    internal GridPathStatus Query(in NavigationPathQuery3D query, NavigationPath3D result, NavigationQueryScratch? scratch, int thread)
    {
        result.Clear();
        result.MapIteration = IterationId;
        var region = FindRegion(query.Start, query.NavigationLayers);
        if (region is null)
        {
            // G3.12: the navigation mesh region closest to the start (within its search extents) answers.
            var mesh = FindMeshRegion(query.Start, query.NavigationLayers, thread);
            if (mesh is null)
                return result.Status = GridPathStatus.InvalidPoint;
            var meshStatus = mesh.Runtime.FindPath(query.Start, query.Target, query.AllowPartialPath, query.Postprocessing, result, mesh, thread);
            if (meshStatus is GridPathStatus.NotFound or GridPathStatus.InvalidPoint)
                result.Clear();
            result.MapIteration = IterationId;
            return result.Status = meshStatus;
        }

        var grid = region.Grid;
        var flat = result.Flat;
        var flatQuery = new NavigationPathQuery2D(new Vector2(query.Start.X, query.Start.Z), new Vector2(query.Target.X, query.Target.Z),
            query.NavigationLayers, query.Postprocessing, query.AllowPartialPath);
        var status = NavigationMap2D.QueryGrid(grid, flatQuery, flat, scratch?.GridFor(grid) ?? grid.Search);
        if (status is GridPathStatus.NotFound or GridPathStatus.InvalidPoint)
            return result.Status = status;
        flat.PartBuffer[..flat.Count].Fill(region);
        flat.NameOwners();
        flat.Region = null;
        result.Lift(region.Height);
        result.Region = region.Node as NavigationGrid3D;
        return result.Status = status;
    }

    /// <summary>
    /// The closest point to <paramref name="point"/> an agent can stand on: on the grid plane under it when its cell is
    /// walkable, else the centre of the nearest walkable cell of a region on <paramref name="navigationLayers"/> (by 3D
    /// distance), else <paramref name="point"/>.
    /// </summary>
    public Vector3 GetClosestPoint(Vector3 point, uint navigationLayers = 1)
    {
        var best = point;
        var bestDistance = float.PositiveInfinity;
        for (var i = 0; i < _grids.Count; i++)
        {
            var region = _grids[i];
            if ((region.Layers & navigationLayers) == 0)
                continue;
            if (!NavigationMap2D.ClosestOnGrid(region.Grid, new Vector2(point.X, point.Z), out var flat))
                continue;
            var candidate = new Vector3(flat.X, region.Height, flat.Y);
            var d = Vector3.DistanceSquared(candidate, point);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = candidate;
            }
        }

        for (var i = 0; i < _meshes.Count; i++)
        {
            var mesh = _meshes[i];
            if (!mesh.Enabled || (mesh.Layers & navigationLayers) == 0 || !mesh.Runtime.ClosestPoint(point, out var candidate, out _))
                continue;
            var d = Vector3.DistanceSquared(candidate, point);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = candidate;
            }
        }

        return best;
    }

    // The enabled navmesh region on the layers whose closest point to `position` is nearest (ties: registration order).
    internal MapMesh3D? FindMeshRegion(Vector3 position, uint layers, int thread = 0)
    {
        MapMesh3D? best = null;
        var bestDistance = float.PositiveInfinity;
        for (var i = 0; i < _meshes.Count; i++)
        {
            var mesh = _meshes[i];
            if (!mesh.Enabled || (mesh.Layers & layers) == 0 || !mesh.Runtime.ClosestPoint(position, out var closest, out _, thread))
                continue;
            var d = Vector3.DistanceSquared(closest, position);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = mesh;
            }
        }

        return best;
    }

    internal MapGrid? FindRegion(Vector3 position, uint layers)
    {
        for (var i = 0; i < _grids.Count; i++)
        {
            var region = _grids[i];
            if ((region.Layers & layers) == 0)
                continue;
            var grid = region.Grid;
            if (!grid.IsDirty && grid.IsInBounds(grid.GetPointAt(new Vector2(position.X, position.Z))))
                return region;
        }

        return null;
    }
}
