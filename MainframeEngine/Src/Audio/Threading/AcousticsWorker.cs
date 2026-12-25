using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>A static body near the listener.</summary>
/// <param name="Shape">Its shape.</param>
/// <param name="Place">Where that is, around the middle of what is near.</param>
/// <param name="Surface">What sound does there.</param>
internal readonly record struct AcousticsWall(Shape3D Shape, Transform3D Place, SoundReflection Surface);

/// <summary>
/// Has an <see cref="AudioAcoustics"/> work out the reverb on a thread of its own, up to ten times a second while the listener moves or what is around changes. The game thread only says where
/// they are.
/// </summary>
internal sealed class AcousticsWorker : IDisposable
{
    private const int MillisecondsBetween = 100;
    private const float Moved = 0.05f; // metres
    private const int MaxTriangles = 200_000;

    private static readonly ProfilerMarker UpdateMarker = new("Acoustics", ProfilerCategory.Audio);

    private readonly AudioAcoustics _acoustics;
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _wake = new(); // set while there may be work
    private readonly Thread? _thread;
    private readonly ConditionalWeakTable<Shape3D, Hull> _hulls = [];
    private List<AcousticsWall>? _walls; // told, and not yet passed on
    private Vector3 _listener;
    private bool _told;
    private readonly ManualResetEventSlim _stop = new();

    // Of the thread alone.
    private readonly TriangleSoup _soup = new();
    private readonly List<Vector3> _corners = [];
    private readonly List<int> _kinds = [];
    private readonly List<SoundReflection> _surfaces = [];
    private Vector3 _done = new(float.NaN);
    private bool _failed;

    private sealed record Hull(Vector3[] Points, Vector3[] Corners);

    /// <param name="acoustics">Prepared already.</param>
    /// <param name="ownThread">Without, it works in <see cref="Tell(Vector3)"/>, for tests that repeat.</param>
    public AcousticsWorker(AudioAcoustics acoustics, bool ownThread)
    {
        _acoustics = acoustics;
        if (!ownThread)
            return;
        _thread = new Thread(Run) { Name = "Acoustics", IsBackground = true, Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Triangles that the reverb is worked out with.</summary>
    public int Triangles { get; private set; }

    /// <summary>Game thread: what is around the listener from now on.</summary>
    public void Tell(List<AcousticsWall> walls)
    {
        lock (_gate)
            _walls = walls;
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

    /// <summary>Game thread: nobody hears it for now.</summary>
    public void Pause()
    {
        lock (_gate)
            _told = false;
        _wake.Reset();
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
        lock (_gate)
        {
            if (!_told || _failed)
                return;
            (walls, listener) = (_walls, _listener);
            _walls = null;
        }

        if (walls is null && Vector3.DistanceSquared(listener, _done) < Moved * Moved || !float.IsFinite(listener.LengthSquared()))
            return;
        using var scope = UpdateMarker.Auto();
        try
        {
            if (walls is not null)
                Pass(walls);
            _acoustics.Update(listener);
            _done = listener;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _failed = true;
            Log.Error($"[Audio] The reverb stays as it is from now on, as working it out failed: {e}");
        }
    }

    private void Pass(List<AcousticsWall> walls)
    {
        _corners.Clear();
        _kinds.Clear();
        _surfaces.Clear();
        var reach = Math.Max(_acoustics.Reach, 1f);
        foreach (var wall in walls)
        {
            var kind = _surfaces.IndexOf(wall.Surface);
            if (kind < 0)
            {
                kind = _surfaces.Count;
                _surfaces.Add(wall.Surface);
            }

            Add(wall.Shape, wall.Place, kind, reach);
            if (_kinds.Count >= MaxTriangles)
            {
                Log.Warning($"[Audio] More than {MaxTriangles:N0} triangles are within {reach} m of the listener; the reverb hears only those. Use AudioServer.AcousticsLayers to leave some out.");
                break;
            }
        }

        Triangles = _kinds.Count;
        _acoustics.SetSurfaces(CollectionsMarshal.AsSpan(_corners), CollectionsMarshal.AsSpan(_kinds), CollectionsMarshal.AsSpan(_surfaces));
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
