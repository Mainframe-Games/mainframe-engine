using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>A static or kinematic body near the listener.</summary>
/// <param name="Shape">Its shape.</param>
/// <param name="Place">Where that is, around the middle of what is near.</param>
/// <param name="Surface">What sound does there.</param>
/// <param name="Reflects">Whether it is a surface for the reverb, which only static ones are.</param>
/// <param name="Blocks">Whether it is in the way of sounds, which go around it.</param>
internal readonly record struct AcousticsWall(Shape3D Shape, Transform3D Place, SoundReflection Surface, bool Reflects, bool Blocks);

/// <summary>
/// Has an <see cref="AudioAcoustics"/> work out the reverb, and works out the ways of sound around corners, on a thread of its own, up to ten times a second while the listener moves or what is
/// around changes. The game thread only says where they are.
/// </summary>
internal sealed class AcousticsWorker : IDisposable
{
    private const int MillisecondsBetween = 100;
    private const float Moved = 0.05f; // metres
    private const float MovedOn = 0.25f; // for the ways around corners
    private const int MaxTriangles = 200_000;

    private static readonly ProfilerMarker UpdateMarker = new("Acoustics", ProfilerCategory.Audio);

    private AudioAcoustics? _acoustics;
    private bool _wantsPaths;
    private SoundPaths? _paths; // to ask; under the gate
    private SoundPaths? _nextPaths; // of the thread
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _wake = new(); // set while there may be work
    private readonly Thread? _thread;
    private readonly ConditionalWeakTable<Shape3D, Hull> _hulls = [];
    private List<AcousticsWall>? _walls; // told, and not yet passed on
    private bool _newSurfaces;
    private Vector3 _listener;
    private bool _told;
    private readonly ManualResetEventSlim _stop = new();

    // Of the thread alone.
    private readonly TriangleSoup _soup = new();
    private readonly List<Vector3> _corners = [];
    private readonly List<int> _kinds = [];
    private readonly List<SoundReflection> _surfaces = [];
    private readonly List<Vector3> _blocking = [];
    private Vector3 _done = new(float.NaN);
    private Vector3 _donePaths = new(float.NaN);
    private AudioAcoustics? _doneFor;
    private bool _failed;

    private sealed record Hull(Vector3[] Points, Vector3[] Corners);

    /// <param name="ownThread">Without, it works in <see cref="Tell(Vector3)"/>, for tests that repeat.</param>
    public AcousticsWorker(bool ownThread)
    {
        if (!ownThread)
            return;
        _thread = new Thread(Run) { Name = "Acoustics", IsBackground = true, Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>What surfaces count for: this far from the listener.</summary>
    public const float LeastReach = 40f;

    /// <summary>Triangles that the reverb is worked out with.</summary>
    public int Triangles { get; private set; }

    /// <summary>Game thread: what is around the listener from now on.</summary>
    /// <param name="walls">All of it.</param>
    /// <param name="newSurfaces">Whether that changes the reverb, and not only the ways around corners.</param>
    public void Tell(List<AcousticsWall> walls, bool newSurfaces)
    {
        lock (_gate)
            (_walls, _newSurfaces) = (walls, _newSurfaces || newSurfaces);
    }

    /// <summary>Game thread, each frame: where the listener is.</summary>
    public void Tell(Vector3 listener)
    {
        lock (_gate)
            (_listener, _told) = (listener, true);
        if (_thread is null)
            Work();
        else if (!_wake.IsSet)
            _wake.Set();
    }

    /// <summary>Game thread: what is wanted from now on. <see cref="Tell(List{AcousticsWall}, bool)"/> has to follow when there is something new.</summary>
    public void Want(AudioAcoustics? acoustics, bool paths)
    {
        lock (_gate)
            (_acoustics, _wantsPaths, _told) = (acoustics, paths, false);
        if (acoustics is null && !paths)
            _wake.Reset();
    }

    /// <summary>Game thread: <see cref="SoundPaths.Find"/> as of the last time.</summary>
    public bool FindWay(Vector3 place, out Vector3 corner, out float length, out float turn)
    {
        lock (_gate) // the thread only has it to put the next one in
        {
            if (_paths is not null)
                return _paths.Find(place, out corner, out length, out turn);
        }

        (corner, length, turn) = (place, 0f, 0f);
        return false;
    }

    public void Dispose()
    {
        _stop.Set();
        _wake.Set();
        _thread?.Join();
        _wake.Dispose();
        _stop.Dispose();
    }

    private void Run()
    {
        while (true)
        {
            _wake.Wait();
            if (!_stop.IsSet)
                Work();
            if (_stop.Wait(MillisecondsBetween))
                return;
        }
    }

    private void Work()
    {
        List<AcousticsWall>? walls;
        Vector3 listener;
        AudioAcoustics? acoustics;
        bool wantsPaths, newSurfaces;
        lock (_gate)
        {
            if (!_told || _failed)
                return;
            (walls, listener, acoustics, wantsPaths) = (_walls, _listener, _acoustics, _wantsPaths);
            newSurfaces = _newSurfaces && walls is not null;
            (_walls, _newSurfaces) = (null, _newSurfaces && walls is null);
        }

        if (!float.IsFinite(listener.LengthSquared()))
            return;
        var hears = acoustics is not null && (newSurfaces || acoustics != _doneFor || !(Vector3.DistanceSquared(listener, _done) < Moved * Moved));
        var goes = wantsPaths && (walls is not null || !(Vector3.DistanceSquared(listener, _donePaths) < MovedOn * MovedOn));
        if (walls is null && !hears && !goes)
            return;
        using var scope = UpdateMarker.Auto();
        try
        {
            if (walls is not null)
                Pass(walls, acoustics, newSurfaces);
            if (hears)
            {
                acoustics!.Update(listener);
                (_done, _doneFor) = (listener, acoustics);
            }

            if (goes)
            {
                _nextPaths ??= new SoundPaths(_paths);
                _nextPaths.Build(CollectionsMarshal.AsSpan(_blocking), listener);
                _donePaths = listener;
                lock (_gate)
                    (_paths, _nextPaths) = (_nextPaths, _paths);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _failed = true;
            Log.Error($"[Audio] The reverb and the ways around corners stay as they are from now on, as working them out failed: {e}");
        }
    }

    private void Pass(List<AcousticsWall> walls, AudioAcoustics? acoustics, bool newSurfaces)
    {
        _corners.Clear();
        _kinds.Clear();
        _surfaces.Clear();
        _blocking.Clear();
        var reach = Math.Max(acoustics?.Reach ?? 0f, LeastReach);
        foreach (var wall in walls)
        {
            var kind = _surfaces.IndexOf(wall.Surface);
            if (kind < 0)
            {
                kind = _surfaces.Count;
                _surfaces.Add(wall.Surface);
            }

            var first = _corners.Count;
            Add(wall.Shape, wall.Place, kind, reach);
            if (wall.Blocks)
                _blocking.AddRange(CollectionsMarshal.AsSpan(_corners)[first..]);
            if (!wall.Reflects)
            {
                CollectionsMarshal.SetCount(_corners, first);
                CollectionsMarshal.SetCount(_kinds, first / 3);
            }

            if (Math.Max(_kinds.Count, _blocking.Count / 3) >= MaxTriangles)
            {
                Log.Warning($"[Audio] More than {MaxTriangles:N0} triangles are within {reach} m of the listener; the reverb and sounds around corners have only those. Use AudioServer.AcousticsLayers and OccluderLayers to leave some out.");
                break;
            }
        }

        Triangles = _kinds.Count;
        if (newSurfaces)
            acoustics?.SetSurfaces(CollectionsMarshal.AsSpan(_corners), CollectionsMarshal.AsSpan(_kinds), CollectionsMarshal.AsSpan(_surfaces));
    }

    private void Add(Shape3D shape, in Transform3D place, int kind, float reach)
    {
        if (shape is CompoundShape3D compound)
        {
            for (var i = 0; i < compound.Shapes.Length; i++)
            {
                if (compound.Shapes[i] is { } part)
                    Add(part, place * compound.PlaceOf(i), kind, reach);
            }

            return;
        }

        if (shape is ConvexPolygonShape3D convex) // its faces take long to find
        {
            if (!_hulls.TryGetValue(shape, out var hull) || hull.Points != convex.Points)
            {
                _soup.Clear();
                _soup.AddShape(shape, Transform3D.Identity);
                hull = new Hull(convex.Points, _soup.Corners().ToArray());
                _hulls.AddOrUpdate(shape, hull);
            }

            for (var i = 0; i < hull.Corners.Length; i += 3)
                Add(place.TransformPoint(hull.Corners[i]), place.TransformPoint(hull.Corners[i + 1]), place.TransformPoint(hull.Corners[i + 2]), kind, reach);
            return;
        }

        _soup.Clear();
        _soup.AddShape(shape, place);
        var corners = _soup.Corners();
        for (var i = 0; i < corners.Length; i += 3)
            Add(corners[i], corners[i + 1], corners[i + 2], kind, reach);
    }

    // Large grounds are cut to what is near.
    private void Add(Vector3 a, Vector3 b, Vector3 c, int kind, float reach)
    {
        var nearest = Vector3.Clamp(default, Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
        if (_kinds.Count >= MaxTriangles || !(nearest.LengthSquared() < reach * reach))
            return;
        _corners.Add(a);
        _corners.Add(b);
        _corners.Add(c);
        _kinds.Add(kind);
    }
}
