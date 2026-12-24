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
    private readonly List<DetourMesh3D> _surfaces = []; // of the meshes: tiles share one
    private readonly List<(uint Iteration, MapChange3D What)> _changes = [];
    private uint _changesFrom; // the iteration that _changes start after
    private const int MostChanges = 256;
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

    /// <summary>The meshes of the entities.</summary>
    internal List<MapMesh3D> Meshes => _meshes;

    /// <summary>What paths on meshes are searched on: one for each mesh that stands alone, one for all tiles that belong together.</summary>
    internal List<DetourMesh3D> Surfaces => _surfaces;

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
        IterationId++;
        if (_changes.Count > MostChanges)
        {
            _changes.Clear();
            _changesFrom = IterationId - 1;
        }

        if (_partsLeft)
            _changes.Add((IterationId, MapChange3D.Everywhere));
        _partsLeft = false;
        _grids.Clear();
        _meshes.Clear();
        _surfaces.Clear();
        if (_entities is null)
            return;
        _grids.AddRange(_entities.Grids);
        _meshes.AddRange(_entities.Meshes);
        foreach (var mesh in _meshes)
        {
            if (mesh.IsLoaded && !(mesh.Tiles is not null && _surfaces.Contains(mesh.Runtime)))
                _surfaces.Add(mesh.Runtime);
        }

        foreach (var change in _entities.Changes)
            _changes.Add((IterationId, change));
        _entities.Changes.Clear();
    }

    /// <summary>Whether a path that was found in <paramref name="iteration"/> may be another one now: ground changed along it, or it did not reach its target. On any thread between syncs.</summary>
    internal bool HasChangedFor(NavigationPath3D path, uint iteration)
    {
        if (path.Status != GridPathStatus.Found || iteration < _changesFrom)
            return true;
        for (var i = _changes.Count - 1; i >= 0 && _changes[i].Iteration > iteration; i--)
        {
            if (_changes[i].What.Touches(path.Points))
                return true;
        }

        return false;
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
            var mesh = FindSurface(query.Start, query.NavigationLayers, thread);
            if (mesh is null)
                return result.Status = GridPathStatus.InvalidPoint;
            var meshStatus = mesh.FindPath(query.Start, query.Target, query.AllowPartialPath, query.Postprocessing, result, thread);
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

        for (var i = 0; i < _surfaces.Count; i++)
        {
            var mesh = _surfaces[i];
            if ((mesh.Layers & navigationLayers) == 0 || !mesh.ClosestPoint(point, out var candidate, out _))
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
    private DetourMesh3D? FindSurface(Vector3 position, uint layers, int thread = 0)
    {
        DetourMesh3D? best = null;
        var bestDistance = float.PositiveInfinity;
        for (var i = 0; i < _surfaces.Count; i++)
        {
            var mesh = _surfaces[i];
            if ((mesh.Layers & layers) == 0 || !mesh.ClosestPoint(position, out var closest, out _, thread))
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

/// <summary>A square of the map (X and Z) where ground came, went or became another.</summary>
internal readonly record struct MapChange3D(Vector2 Min, Vector2 Max)
{
    private const float Margin = 1f; // a path along the border bends when the neighbour comes

    public static MapChange3D Everywhere => new(new Vector2(float.NegativeInfinity), new Vector2(float.PositiveInfinity));

    /// <summary>Whether some part of the path may be in it.</summary>
    public bool Touches(ReadOnlySpan<Vector3> path)
    {
        if (float.IsInfinity(Min.X))
            return true;
        for (var i = 1; i < path.Length; i++)
        {
            var (a, b) = (new Vector2(path[i - 1].X, path[i - 1].Z), new Vector2(path[i].X, path[i].Z));
            var (least, most) = (Vector2.Min(a, b), Vector2.Max(a, b));
            if (least.X > Max.X + Margin || least.Y > Max.Y + Margin || most.X < Min.X - Margin || most.Y < Min.Y - Margin)
                continue;
            // The box of the leg meets the square: it misses it still when all four corners are on one side of it.
            var across = new Vector2(a.Y - b.Y, b.X - a.X);
            var middle = MathF.Abs(Vector2.Dot(across, (Min + Max) / 2f - a));
            var half = (Max - Min) / 2f + new Vector2(Margin);
            if (middle <= half.X * MathF.Abs(across.X) + half.Y * MathF.Abs(across.Y))
                return true;
        }

        return path.Length < 2;
    }
}
