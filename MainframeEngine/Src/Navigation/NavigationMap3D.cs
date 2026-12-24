using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The navigation of one <see cref="World3D"/>: the grids (<see cref="Ecs.WalkableGrid3D"/>) and meshes (<see cref="Ecs.WalkableArea3D"/>) of its entities, with the 2D
/// map's sync points (changes apply after each fixed step, or in the frame's process without one; a sync that changed anything bumps <see cref="IterationId"/>). Grid
/// queries run on the XZ plane with the 2D map's grid code (<see cref="NavigationMap2D.QueryGrid"/>) and are lifted to the grid's height. Main thread.
/// </summary>
public sealed class NavigationMap3D
{
    private readonly List<MapGrid> _grids = []; // in use since the last sync
    private readonly List<MapMesh3D> _meshes = [];
    private WalkableEntities3D? _entities;
    private bool _partsLeft; // of entities that are no longer on the map

    internal NavigationMap3D(World3D world)
    {
        World = world;
    }

    public World3D World { get; }

    /// <summary>The viewport whose <see cref="SceneViewport.DebugLines"/> the debug draw writes into.</summary>
    public SceneViewport? Viewport { get; internal set; }

    /// <summary>Bumped by every sync that changed something.</summary>
    public uint IterationId { get; private set; }

    /// <summary>The meshes that paths are searched on.</summary>
    internal List<MapMesh3D> Meshes => _meshes;

    /// <summary>The grids that paths are searched on.</summary>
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
            _partsLeft |= _meshes.Count + _grids.Count > 0;
        }
    }

    internal bool IsEmpty => _entities is null && _meshes.Count + _grids.Count == 0;

    /// <summary>Applies pending changes now (tools and tests; the server syncs every tick).</summary>
    public void ForceSync() => Sync();

    internal void Sync()
    {
        var changed = (_entities?.Update() ?? false) | _partsLeft;
        if (!changed)
            return;
        using var scope = NavigationMarkers.Sync.Auto();
        _partsLeft = false;
        IterationId++;
        _grids.Clear();
        _meshes.Clear();
        if (_entities is not null)
        {
            _grids.AddRange(_entities.Grids);
            _meshes.AddRange(_entities.Meshes);
        }
    }

    /// <summary>
    /// Finds a path for <paramref name="query"/> into <paramref name="result"/> (reused: allocation-free once its buffers
    /// fit). The grid is the first on the query's layers whose cells contain the start's XZ; the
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
            // G3.12: the navigation mesh closest to the start (within its search extents) answers.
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
        result.Lift(region.Height);
        return result.Status = status;
    }

    /// <summary>
    /// The closest point to <paramref name="point"/> an agent can stand on: on the grid plane under it when its cell is
    /// walkable, else the centre of the nearest walkable cell of a grid on <paramref name="navigationLayers"/> (by 3D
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
            if ((mesh.Layers & navigationLayers) == 0 || !mesh.Runtime.ClosestPoint(point, out var candidate, out _))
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

    // The navmesh on the layers whose closest point to `position` is nearest (ties: the first).
    internal MapMesh3D? FindMeshRegion(Vector3 position, uint layers, int thread = 0)
    {
        MapMesh3D? best = null;
        var bestDistance = float.PositiveInfinity;
        for (var i = 0; i < _meshes.Count; i++)
        {
            var mesh = _meshes[i];
            if ((mesh.Layers & layers) == 0 || !mesh.Runtime.ClosestPoint(position, out var closest, out _, thread))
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
