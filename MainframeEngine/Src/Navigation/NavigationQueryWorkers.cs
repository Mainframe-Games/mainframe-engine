namespace MainframeEngine;

/// <summary>
/// A queued async path query (G3.10), returned by <see cref="NavigationMap2D.QueryPathAsync"/>. A value type: keeping or
/// copying it allocates nothing. Its result is written into <see cref="Result"/> at the map's next sync; until
/// <see cref="IsCompleted"/>, <see cref="Result"/> holds whatever it held before.
/// </summary>
public readonly struct NavigationPathRequest
{
    private readonly NavigationQueryWorkers? _owner;
    private readonly long _ticket;

    internal NavigationPathRequest(NavigationQueryWorkers owner, long ticket, NavigationPath2D result)
    {
        _owner = owner;
        _ticket = ticket;
        Result = result;
    }

    /// <summary>The path the result is delivered into (null for a default request).</summary>
    public NavigationPath2D? Result { get; }

    /// <summary>Whether a request was made (a default value is not one).</summary>
    public bool IsValid => _owner is not null;

    /// <summary>True once the result was delivered (at the map's next sync after the request), or the request cancelled.</summary>
    public bool IsCompleted => _owner is null || _owner.IsDone(_ticket);

    /// <summary>The delivered status (<see cref="GridPathStatus.NotFound"/> before delivery or when cancelled).</summary>
    public GridPathStatus Status => IsCompleted && Result is { } result && !WasCancelled ? result.Status : GridPathStatus.NotFound;

    /// <summary>Whether <see cref="Cancel"/> stopped the request before its delivery.</summary>
    public bool WasCancelled => _owner?.IsCancelled(_ticket) ?? false;

    /// <summary>Drops the request if it was not delivered yet: <see cref="Result"/> is left as it is. Main thread.</summary>
    public void Cancel() => _owner?.Cancel(_ticket);
}

/// <summary>A lane's search scratch: a grid search sized to the largest grid it searched, and a navmesh search.</summary>
internal sealed class NavigationQueryScratch
{
    private readonly GridSearch _grid = new();

    public NavMeshSearch Mesh { get; } = new();

    public GridSearch GridFor(AStarGrid2D grid)
    {
        _grid.EnsureCapacity(grid.Width * grid.Height);
        return _grid;
    }

    /// <summary>Grows to every grid and the mesh of <paramref name="map"/> now (main thread, no query running).</summary>
    public void Prepare(NavigationMap2D map)
    {
        foreach (var region in map.RegionList)
            GridFor(region.LiveGrid);
        if (map.Mesh.PolyCount > 0)
            Mesh.Reset(map.Mesh);
    }
}

/// <summary>
/// G3.10: the async path queries of a <see cref="NavigationServer2D"/>'s maps, run on the engine's job workers (#242).
/// <see cref="Submit"/> (main thread) puts a request in a reused slot and, unless a query job is still running, schedules
/// one with <see cref="WorkerCount"/> chunks, its lanes: each lane pulls slots from a shared counter and runs them with
/// its own <see cref="NavigationQueryScratch"/> into the slot's own path. A lane belongs to one thread at a time (a job's
/// chunk), so scratch memory is per lane, as many as the old worker threads were. While no job runs, <see cref="Submit"/>
/// grows every lane's scratch to the map, so growth happens on the main thread when a bigger map first appears, never at a
/// later tick on whichever thread runs the lane. <see cref="Complete"/>, called by every map sync before the map
/// changes, completes the job (the main thread helps), runs any request submitted after the lanes stopped pulling, and
/// copies each result into its caller's path in submission order.
/// Nothing changes a map between its syncs, so the lanes read the live grids and mesh without snapshots, and every
/// result depends only on the map at submission and the query: delivery is always the next sync. With
/// <see cref="WorkerCount"/> 0 the requests run on the main thread inside <see cref="Complete"/> (the same results; tests,
/// platforms without threads). Allocation-free once the slots, paths and scratches have grown and the job workers started.
/// </summary>
internal sealed class NavigationQueryWorkers : IDisposable, IJobChunk
{
    private readonly NavigationQueryScratch _mainScratch = new();
    private NavigationQueryScratch[] _lanes = [];
    private Slot[] _slots = new Slot[16];
    private int _count;          // slots submitted since the last Complete (published after the slot)
    private int _next;           // the next slot to run (claimed by compare-exchange, never past _count)
    private long _nextTicket = 1;
    private long _deliveredThrough; // every ticket ≤ this was delivered or cancelled
    private int _workerCount = DefaultWorkerCount;
    private int _pathCapacity;   // the largest path any slot grew to: new requests start at it
    private JobHandle _job;
    private bool _disposed;

    /// <summary>The automatic lane count: a quarter of the processors, at least 1 and at most 4.</summary>
    public static int DefaultWorkerCount => Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    /// <summary>The job system the lanes run on (<see cref="Jobs"/>'s; tests set a private one while nothing is pending).</summary>
    public JobScheduler Scheduler
    {
        get => field ??= Jobs.Shared;
        set
        {
            Complete();
            field = value;
        }
    }

    /// <summary>Parallel lanes that run requests (0: the main thread runs them at the next sync).</summary>
    public int WorkerCount
    {
        get => _workerCount;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Complete(); // never change the lanes while they run
            _workerCount = value;
            EnsureLanes(value);
        }
    }

    public NavigationQueryWorkers() => EnsureLanes(_workerCount);

    private void EnsureLanes(int count)
    {
        var old = _lanes.Length;
        if (old >= count)
            return;
        Array.Resize(ref _lanes, count);
        for (var i = old; i < count; i++)
            _lanes[i] = new NavigationQueryScratch();
    }

    /// <summary>Requests submitted and not delivered yet.</summary>
    public int Pending => _count;

    public NavigationPathRequest Submit(NavigationMap2D map, in NavigationPathQuery2D query, NavigationPath2D result)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var ticket = _nextTicket++;
        if (_count == _slots.Length)
        {
            var grown = _slots;
            Array.Resize(ref grown, _count * 2);
            Volatile.Write(ref _slots, grown); // lanes read the array after the count, so they see this one
        }

        var slot = _slots[_count] ??= new Slot();
        slot.Path.EnsureCapacity(_pathCapacity); // here, not on the lane that first meets a long path at some later tick
        slot.Map = map;
        slot.Query = query;
        slot.Target = result;
        slot.Ticket = ticket;
        slot.Cancelled = false;
        Volatile.Write(ref _count, _count + 1);

        if (_workerCount > 0 && _job.IsCompleted)
        {
            for (var i = 0; i < _workerCount; i++)
                _lanes[i].Prepare(map); // no lane runs now: grow them here, on the main thread
            _job = Scheduler.Schedule(_workerCount, this, default, NavigationMarkers.AsyncLane);
        }

        return new NavigationPathRequest(this, ticket, result);
    }

    /// <summary>Waits for every submitted request, then delivers them in submission order. Main thread.</summary>
    public void Complete()
    {
        if (_count == 0)
            return;
        using (NavigationMarkers.AsyncWait.Auto())
        {
            _job.Complete();
            // With no lanes, every request runs here; with lanes, only those submitted after every lane stopped pulling.
            var scratch = _workerCount > 0 ? _lanes[0] : _mainScratch;
            while (TryClaim(out var slot))
                Run(slot, scratch);
        }

        for (var i = 0; i < _count; i++)
        {
            var slot = _slots[i];
            if (!slot.Cancelled)
                slot.Target!.CopyFrom(slot.Path);
            _pathCapacity = Math.Max(_pathCapacity, slot.Path.Capacity);
            slot.Map = null;
            slot.Target = null;
        }

        _deliveredThrough = _slots[_count - 1].Ticket;
        _count = 0;
        _next = 0;
    }

    /// <summary>A lane: runs requests until none are left, with the lane's scratch.</summary>
    void IJobChunk.Execute(int chunk, int thread)
    {
        var scratch = _lanes[chunk];
        while (TryClaim(out var slot))
            Run(slot, scratch);
    }

    private bool TryClaim(out Slot slot)
    {
        while (true)
        {
            var next = Volatile.Read(ref _next);
            if (next >= Volatile.Read(ref _count))
            {
                slot = null!;
                return false;
            }

            if (Interlocked.CompareExchange(ref _next, next + 1, next) == next)
            {
                slot = Volatile.Read(ref _slots)[next];
                return true;
            }
        }
    }

    public bool IsDone(long ticket) => ticket <= _deliveredThrough || IsCancelled(ticket);

    public bool IsCancelled(long ticket)
    {
        for (var i = 0; i < _count; i++)
            if (_slots[i].Ticket == ticket)
                return _slots[i].Cancelled;
        return false;
    }

    public void Cancel(long ticket)
    {
        for (var i = 0; i < _count; i++)
            if (_slots[i].Ticket == ticket)
                _slots[i].Cancelled = true; // a lane may still run it; delivery skips it
    }

    /// <summary>Delivers what is pending.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        Complete();
        _disposed = true;
    }

    private static void Run(Slot slot, NavigationQueryScratch scratch)
    {
        if (slot.Cancelled)
            return;
        try
        {
            slot.Map!.Query(slot.Query, slot.Path, scratch);
        }
        catch (Exception e)
        {
            slot.Path.Clear();
            slot.Path.Status = GridPathStatus.InvalidPoint;
            Log.Error($"[Navigation] An async path query failed: {e.Message}");
        }
    }

    private sealed class Slot
    {
        public readonly NavigationPath2D Path = new(64);
        public NavigationMap2D? Map;
        public NavigationPathQuery2D Query;
        public NavigationPath2D? Target;
        public long Ticket;
        public volatile bool Cancelled;
    }
}
