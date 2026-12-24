using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;

namespace MainframeEngine;

/// <summary>
/// A <see cref="NavigationMesh"/> to search paths on: its Detour tile in
/// a <c>DtNavMesh</c> with a <c>DtNavMeshQuery</c> per thread (DotRecast, ADR 0264) — placed by a
/// transform (queries go to the space of the mesh and back). Loaded by the map at a sync; queries reuse their buffers
/// (DotRecast's span overloads): 0 bytes per query.
/// </summary>
internal class DetourMesh3D
{
    private const int MaxPolys = 1024;
    private readonly DtQueryDefaultFilter _filter = new();
    private DtNavMesh? _mesh;
    private MapPart? _owner;
    private Lane[] _lanes = []; // by thread index, 0 the main thread's; empty while nothing is loaded
    private Transform3D _toLocal = Transform3D.Identity;
    private Transform3D _toGlobal = Transform3D.Identity;
    private RcVec3f _extents;

    // What one thread searches with: Detour reads the mesh from any number of threads, each with a query of its own.
    private sealed class Lane(DtNavMesh mesh)
    {
        public readonly DtNavMeshQuery Query = new(mesh);
        public readonly long[] Path = new long[MaxPolys];
        public readonly DtStraightPath[] Straight = new DtStraightPath[MaxPolys];
    }

    public DetourMesh3D(MapPart? owner = null) => _owner = owner;

    public bool IsLoaded => _lanes.Length > 0;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers { get; set; } = 1;

    protected DtNavMesh? Mesh => _mesh;

    /// <summary>Lets threads 0 to <paramref name="count"/> − 1 search at the same time (main thread, no search running).</summary>
    public void PrepareThreads(int count)
    {
        var had = _lanes.Length;
        if (had == 0 || had >= count)
            return;
        Array.Resize(ref _lanes, count);
        for (var i = had; i < count; i++)
            _lanes[i] = new Lane(_mesh!);
    }

    public int Version { get; private set; } = -1;

    public Transform3D Placed { get; private set; } = Transform3D.Identity;

    /// <summary>Loads <paramref name="mesh"/>'s tile (main thread, at a sync). False (and a reason) when it has none or it is corrupt.</summary>
    public bool Load(NavigationMesh mesh, in Transform3D global, out string? error)
    {
        Version = mesh.Version;
        Place(global);
        _lanes = [];
        if (mesh.TakeTile(out error) is not { } data)
            return false;
        var nav = new DtNavMesh();
        if (nav.Init(data, Math.Clamp(mesh.VerticesPerPolygon, 3, 6), 0).Failed())
        {
            error = "Detour could not load the tile";
            return false;
        }

        Use(nav, mesh);
        return true;
    }

    protected void Use(DtNavMesh nav, NavigationMesh mesh)
    {
        _mesh = nav;
        _lanes = [new Lane(nav)];
        // Nearest-polygon searches look this far: two agent radii across, an agent height up and down.
        _extents = new RcVec3f(MathF.Max(mesh.AgentRadius * 2f, mesh.CellSize * 4f), MathF.Max(mesh.AgentHeight, mesh.CellHeight * 4f),
            MathF.Max(mesh.AgentRadius * 2f, mesh.CellSize * 4f));
    }

    public void Unload()
    {
        _lanes = [];
        _mesh = null;
        Version = -1;
    }

    public void Place(in Transform3D global)
    {
        Placed = global;
        _toGlobal = global;
        _toLocal = global.AffineInverse();
    }

    /// <summary>The closest point of the mesh to <paramref name="point"/> (global) within the search extents.</summary>
    public bool ClosestPoint(Vector3 point, out Vector3 closest, out long poly, int thread = 0)
    {
        closest = point;
        poly = 0;
        if (_lanes.Length == 0)
            return false;
        var query = _lanes[thread].Query;
        var local = ToRc(_toLocal.TransformPoint(point));
        if (query.FindNearestPoly(local, _extents, _filter, out poly, out var nearest, out _).Failed() || poly == 0)
            return false;
        closest = _toGlobal.TransformPoint(FromRc(nearest));
        return true;
    }

    /// <summary>
    /// A path from <paramref name="start"/> to <paramref name="target"/> (global) into <paramref name="result"/>: the start
    /// and target snap to the mesh within the search extents; an unreachable target, or one off the mesh, gives the path to
    /// the closest point (<see cref="GridPathStatus.Partial"/>), or <see cref="GridPathStatus.NotFound"/> without partial
    /// paths. <see cref="NavigationPathPostprocessing.CorridorFunnel"/> is Detour's straight path; the others add the
    /// crossing of every polygon edge.
    /// </summary>
    public GridPathStatus FindPath(Vector3 start, Vector3 target, bool allowPartial, NavigationPathPostprocessing post,
        NavigationPath3D result, int thread = 0)
    {
        if (!ClosestPoint(start, out _, out var startPoly, thread))
            return GridPathStatus.InvalidPoint;
        var lane = _lanes[thread];
        var (query, path, straight) = (lane.Query, lane.Path, lane.Straight);
        var localStart = ToRc(_toLocal.TransformPoint(start));
        query.FindNearestPoly(localStart, _extents, _filter, out startPoly, out var from, out _);
        var localTarget = ToRc(_toLocal.TransformPoint(target));
        if (query.FindNearestPoly(localTarget, _extents, _filter, out var endPoly, out var to, out _).Failed() || endPoly == 0)
        {
            if (!allowPartial)
                return GridPathStatus.NotFound;
            endPoly = FindTowards(query, localTarget, from, _filter, out to);
        }

        var partial = endPoly == 0 || Horizontal(FromRc(to), FromRc(localTarget)) > 0.05f;
        int count;
        if (endPoly == 0)
        {
            // The target is beyond the search extents: walk to the closest point of the start's island, towards it.
            path[0] = startPoly;
            count = 1;
            query.ClosestPointOnPoly(startPoly, localTarget, out to, out _);
        }
        else
        {
            var status = query.FindPath(startPoly, endPoly, from, to, _filter, path, out count, path.Length);
            if (status.Failed() || count == 0)
                return GridPathStatus.NotFound;
            if (status.IsPartial() || path[count - 1] != endPoly)
            {
                partial = true;
                query.ClosestPointOnPoly(path[count - 1], to, out to, out _);
            }
        }

        if (partial && !allowPartial)
            return GridPathStatus.NotFound;
        var options = post == NavigationPathPostprocessing.CorridorFunnel ? 0 : DtStraightPathOptions.DT_STRAIGHTPATH_ALL_CROSSINGS;
        if (query.FindStraightPath(from, to, path, count, straight, out var corners, straight.Length, options).Failed() || corners == 0)
            return GridPathStatus.NotFound;
        var points = result.MeshPoints(corners);
        var parts = result.Flat.PartBuffer;
        for (var i = 0; i < corners; i++)
        {
            points[i] = _toGlobal.TransformPoint(FromRc(straight[i].pos));
            parts[i] = straight[i].refs != 0 ? OwnerOf(straight[i].refs) : OwnerOf(path[count - 1]); // the end has no polygon of its own
        }

        result.Flat.NameOwners();
        return partial ? GridPathStatus.Partial : GridPathStatus.Found;
    }

    /// <summary>Whose ground a polygon is.</summary>
    protected virtual MapPart? OwnerOf(long poly) => _owner;

    /// <summary>A polygon to go to for a target that is on none: 0 for the one the path starts on.</summary>
    protected virtual long FindTowards(DtNavMeshQuery query, RcVec3f target, RcVec3f from, IDtQueryFilter filter, out RcVec3f point)
    {
        point = target;
        return 0;
    }

    private static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    protected static RcVec3f ToRc(Vector3 v) => new(v.X, v.Y, v.Z);

    protected static Vector3 FromRc(RcVec3f v) => new(v.X, v.Y, v.Z);
}
