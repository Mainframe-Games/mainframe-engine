using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>One instance of a view's draws: a row of its <see cref="RenderRows"/>, or one of its own (<see cref="SingleInstance"/>).</summary>
internal struct PlacedInstance
{
    /// <summary>The row, or <c>~index</c> of a <see cref="SingleInstance"/>.</summary>
    public int Row;

    /// <summary>The view's decals the instance receives (G6.5: bits into <see cref="MeshViewDraws.Decals"/>).</summary>
    public uint DecalMask;
}

/// <summary>An instance the main thread added by itself: it may face the view's camera, so the columns do not have its matrix.</summary>
internal struct SingleInstance
{
    public Matrix4x4 Model;

    /// <summary>Last frame's model matrix, for a prepassed view (set just before the instances are written).</summary>
    public Matrix4x4 Previous;
    public uint ObjectId;

    /// <summary>The node's place in <see cref="RenderWorld.NodeAt"/>.</summary>
    public int Node;

    /// <summary>The instance's row when its columns are up to date, else -1: its node keeps its previous matrix itself.</summary>
    public int Row;

    /// <summary>The model is the row's turned to the camera.</summary>
    public bool FacesCamera;
}

/// <summary>Instances one draw item places next to each other.</summary>
/// <param name="First">Its first in the view's placed instances.</param>
/// <param name="Count">How many.</param>
/// <param name="Place">Where they go in the instance buffer.</param>
internal readonly record struct InstanceRun(int First, int Count, int Place);

/// <summary>
/// The columns of a <see cref="RenderWorld"/>'s chunks, read by row (chunk &lt;&lt; 16 | row). Valid while no instance is added to
/// or removed from the world.
/// </summary>
internal sealed unsafe class RenderRows
{
    private struct Columns
    {
        public RenderInstance* Instances;
        public RenderModel* Models;
        public RenderPreviousModel* Previous;
        public RenderBounds* Bounds;
        public RenderRange* Ranges;
        public int Count;
    }

    private Columns[] _chunks = new Columns[16];

    /// <summary>How many chunks there are.</summary>
    public int Chunks { get; private set; }

    public void Clear() => Chunks = 0;

    public void Add(in ChunkView chunk)
    {
        if (Chunks == _chunks.Length)
            Array.Resize(ref _chunks, _chunks.Length * 2);
        _chunks[Chunks++] = new Columns
        {
            Instances = Pointer<RenderInstance>(chunk),
            Models = Pointer<RenderModel>(chunk),
            Previous = Pointer<RenderPreviousModel>(chunk),
            Bounds = Pointer<RenderBounds>(chunk),
            Ranges = Pointer<RenderRange>(chunk),
            Count = chunk.Count,
        };
    }

    public void CopyFrom(RenderRows other)
    {
        if (_chunks.Length < other.Chunks)
            _chunks = new Columns[other._chunks.Length];
        Array.Copy(other._chunks, _chunks, other.Chunks);
        Chunks = other.Chunks;
    }

    // Chunks are native memory: the columns do not move.
    private static T* Pointer<T>(in ChunkView chunk) where T : unmanaged =>
        (T*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(chunk.ReadColumn<T>()));

    public ReadOnlySpan<RenderInstance> InstancesOf(int chunk) => new(_chunks[chunk].Instances, _chunks[chunk].Count);
    public ReadOnlySpan<RenderBounds> BoundsOf(int chunk) => new(_chunks[chunk].Bounds, _chunks[chunk].Count);
    public ReadOnlySpan<RenderRange> RangesOf(int chunk) => new(_chunks[chunk].Ranges, _chunks[chunk].Count);

    public ref readonly RenderInstance Instance(int row) => ref _chunks[row >>> 16].Instances[row & 0xFFFF];
    public ref readonly Matrix4x4 Model(int row) => ref _chunks[row >>> 16].Models[row & 0xFFFF].Value;
    public ref readonly Aabb Bounds(int row) => ref _chunks[row >>> 16].Bounds[row & 0xFFFF].World;
    public ref readonly RenderRange Range(int row) => ref _chunks[row >>> 16].Ranges[row & 0xFFFF];

    /// <summary>The model matrix the instance had in the frame before <paramref name="frame"/>.</summary>
    public ref readonly Matrix4x4 Previous(int row, uint frame)
    {
        ref readonly var chunk = ref _chunks[row >>> 16];
        row &= 0xFFFF;
        return ref chunk.Instances[row].MovedFrame == frame ? ref chunk.Previous[row].Value : ref chunk.Models[row].Value;
    }
}

/// <summary>
/// Writes a view's instances from the render world's columns into the mapped instance buffer, on all cores (#363,
/// docs/rendering/render-world.md#writing-instances), without a GPU.
/// </summary>
/// <remarks>One caller at a time (the render thread). Allocation-free once its arrays have grown.</remarks>
/// <param name="jobs">The workers to use; the engine's when null.</param>
internal sealed unsafe class InstanceWriter(JobScheduler? jobs = null) : IJobChunk
{
    /// <summary>Instances a worker writes at a time: about 350 KB.</summary>
    private const int ChunkInstances = 4096;

    private InstanceRun[] _runs = new InstanceRun[64];
    private int _runCount;
    private int _count;
    private RenderRows _rows = null!;
    private PlacedInstance[] _placed = [];
    private SingleInstance[] _singles = [];
    private uint _frame;
    private Vector3 _origin;
    private MeshInstanceData* _target;
    private MeshInstanceData* _previous;

    /// <summary>Forgets the runs of the last write.</summary>
    public void Clear() => _runCount = _count = 0;

    /// <summary>Adds <paramref name="count"/> instances from <paramref name="first"/> on; returns their place in the buffer.</summary>
    public int Add(int first, int count)
    {
        if (_runCount == _runs.Length)
            Array.Resize(ref _runs, _runs.Length * 2);
        var place = _count;
        _runs[_runCount++] = new InstanceRun(first, count, place);
        _count += count;
        return place;
    }

    /// <summary>
    /// Writes the added runs to <paramref name="target"/>, and their matrices of the frame before <paramref name="frame"/> to
    /// <paramref name="previous"/> unless that is null, both relative to <paramref name="origin"/>.
    /// </summary>
    public void Write(RenderRows rows, PlacedInstance[] placed, SingleInstance[] singles, uint frame, MeshInstanceData* target, MeshInstanceData* previous,
        Vector3 origin = default)
    {
        (_rows, _placed, _singles, _frame, _origin) = (rows, placed, singles, frame, origin);
        _target = target;
        _previous = previous;
        var chunks = (_count + ChunkInstances - 1) / ChunkInstances;
        if (chunks == 1)
            Execute(0, 0); // not worth waking a worker for
        else if (chunks > 1)
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, EngineMarkers.InstanceWrites).Complete();
        _target = _previous = null;
    }

    /// <inheritdoc/>
    public void Execute(int chunk, int thread)
    {
        var at = chunk * ChunkInstances;
        var end = Math.Min(at + ChunkInstances, _count);
        for (var r = RunAt(at); at < end; r++)
        {
            ref readonly var run = ref _runs[r];
            var skipped = at - run.Place;
            var placed = _placed.AsSpan(run.First + skipped, Math.Min(run.Count - skipped, end - at));
            Write(placed, _target + at);
            if (_previous != null)
                WritePrevious(placed, _previous + at);
            at += placed.Length;
        }
    }

    // The last run that starts at or before a place (no run is empty).
    private int RunAt(int place)
    {
        int low = 0, high = _runCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_runs[middle].Place <= place)
                low = middle;
            else
                high = middle - 1;
        }

        return low;
    }

    private void Write(ReadOnlySpan<PlacedInstance> placed, MeshInstanceData* target)
    {
        var rows = _rows;
        var origin = _origin;
        foreach (ref readonly var instance in placed)
        {
            if (instance.Row >= 0)
            {
                *target++ = new MeshInstanceData(rows.Model(instance.Row), origin, rows.Instance(instance.Row).ObjectId, instance.DecalMask);
            }
            else
            {
                ref readonly var single = ref _singles[~instance.Row];
                *target++ = new MeshInstanceData(single.Model, origin, single.ObjectId, instance.DecalMask);
            }
        }
    }

    private void WritePrevious(ReadOnlySpan<PlacedInstance> placed, MeshInstanceData* target)
    {
        var rows = _rows;
        var origin = _origin;
        foreach (ref readonly var instance in placed)
        {
            if (instance.Row >= 0)
            {
                *target++ = new MeshInstanceData(rows.Previous(instance.Row, _frame), origin, rows.Instance(instance.Row).ObjectId);
            }
            else
            {
                ref readonly var single = ref _singles[~instance.Row];
                *target++ = new MeshInstanceData(single.Previous, origin, single.ObjectId);
            }
        }
    }
}
