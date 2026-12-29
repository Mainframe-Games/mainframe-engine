using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>A row of the GPU scene's first table (<c>SceneBounds</c> in <c>include/gpu_scene.slang</c>): what culling reads of every instance.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSceneBounds
{
    public Vector3 Lower;
    public int Set;
    public Vector3 Upper;
    public uint Flags;

    public const int Size = 32;
}

/// <summary>A row of its second table (<c>SceneDetail</c>): what it reads of those with a visibility range or in view.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSceneDetail
{
    public float Begin;
    public float End;
    public float LodBias;
    public float MaxScale;

    public const int Size = 16;
}

/// <summary>A row of its third table (<c>SceneModel</c>): what drawing needs besides.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSceneModel
{
    public GpuSceneMatrix Model;
    public uint ObjectId;
    public uint MovedFrame;
    public uint Previous;
    public int Set;

    public const int Size = 64;
}

/// <summary>A model matrix without its last column.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSceneMatrix(in Matrix4x4 m)
{
    public Vector4 M0 = new(m.M11, m.M12, m.M13, m.M21);
    public Vector4 M1 = new(m.M22, m.M23, m.M31, m.M32);
    public Vector4 M2 = new(m.M33, m.M41, m.M42, m.M43);

    public const int Size = 48;
    public const int Words = Size / 4;
}

/// <summary>A row on its way to the tables (<c>SceneRow</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSceneRow
{
    public GpuSceneBounds Bounds;
    public GpuSceneModel Model;
    public GpuSceneDetail Detail;
    public int Place;
    public uint Pad0, Pad1, Pad2;

    public const int Size = 128;
}

/// <summary>The different sets of some rows, and how many of the rows each has.</summary>
internal struct GpuSetRows
{
    private int[]? _sets;
    private int[]? _rows;
    private int _count;
    private int _last, _place;

    /// <summary>All of the rows.</summary>
    public int Total;

    public readonly ReadOnlySpan<int> Sets => _sets.AsSpan(0, _count);

    public readonly ReadOnlySpan<int> Rows => _rows.AsSpan(0, _count);

    public void Clear()
    {
        _sets ??= new int[4];
        _rows ??= new int[4];
        _count = Total = 0;
        _last = -1;
    }

    public void Add(int set)
    {
        Total++;
        if (set != _last)
            _place = PlaceOf(_last = set);
        _rows![_place]++;
    }

    private int PlaceOf(int set)
    {
        for (var i = _count - 1; i >= 0; i--)
            if (_sets![i] == set)
                return i;
        if (_count == _sets!.Length)
        {
            Array.Resize(ref _sets, _sets.Length * 2);
            Array.Resize(ref _rows, _sets.Length);
        }

        _sets[_count] = set;
        _rows![_count] = 0;
        return _count++;
    }
}

/// <summary>Some rows of a chunk.</summary>
internal struct GpuRowList
{
    private int[]? _rows;
    private int _count;

    public readonly int Count => _count;

    public readonly ReadOnlySpan<int> Rows => _rows.AsSpan(0, _count);

    public void Clear()
    {
        _rows ??= new int[4];
        _count = 0;
    }

    public void Add(int row)
    {
        if (_count == _rows!.Length)
            Array.Resize(ref _rows, _count * 2);
        _rows[_count++] = row;
    }
}

/// <summary>What the GPU scene knows of a chunk of the render world: where its rows are, and which sets the GPU draws of them.</summary>
internal struct GpuSceneChunk
{
    private ulong _tick;
    private int _count;
    private int _setChanges;

    /// <summary>The place of its first row in the tables (-1: none yet), and how many places it has.</summary>
    public int First, Capacity;

    /// <summary>Rows as of the last <see cref="Update"/>.</summary>
    public readonly int Count => _count;

    /// <summary>Some of its rows may not be in the tables as they are now.</summary>
    public bool Changed;

    /// <summary>Rows the GPU draws, when they are in view, and those it draws into shadow maps.</summary>
    public GpuSetRows Drawn, Casting;

    /// <summary>The rows the CPU has to draw, and those it has to cull for shadow passes.</summary>
    public GpuRowList OnCpu, CastingOnCpu;

    /// <summary>The version of the world's rows it was last listed in.</summary>
    public int Listed;

    /// <summary>Reads the rows again when one changed; the parameters are <see cref="RenderChunk.Update"/>'s.</summary>
    public void Update(in ChunkView chunk, ulong tick, RenderSetInfo[] sets, int setChanges)
    {
        var changed = _count != chunk.Count || chunk.HasChanged<RenderInstance>(_tick);
        if (!changed && _setChanges == setChanges)
            return;
        Changed |= changed;
        _tick = tick;
        _count = chunk.Count;
        _setChanges = setChanges;
        Drawn.Clear();
        Casting.Clear();
        OnCpu.Clear();
        CastingOnCpu.Clear();
        var instances = chunk.ReadColumn<RenderInstance>();
        for (var i = 0; i < instances.Length; i++)
        {
            ref readonly var instance = ref instances[i];
            if ((instance.Flags & GpuScene.Drawn) != GpuScene.Drawn)
                continue;
            ref readonly var set = ref sets[instance.Set];
            if (GpuScene.Draws(instance.Flags, set))
                Drawn.Add(instance.Set);
            else
                OnCpu.Add(i);
            if ((instance.Flags & RenderInstanceFlags.CastsShadows) == 0 || set.Casters.Length == 0)
                continue;
            if (GpuScene.Casts(instance.Flags))
                Casting.Add(instance.Set);
            else
                CastingOnCpu.Add(i);
        }
    }

    /// <summary>Forgets the rows, but not their place.</summary>
    public void Reset()
    {
        _tick = 0;
        _count = -1;
        Changed = true;
        Drawn.Clear(); // here, so that the first instance of a chunk allocates nothing in the middle of a game
        Casting.Clear();
        OnCpu.Clear();
        CastingOnCpu.Clear();
    }
}

/// <summary>
/// The instances of a <see cref="RenderWorld"/> in tables on the GPU (#442, docs/rendering/gpu-scene.md), which
/// <see cref="GpuCull"/> culls for a view. A chunk of the world has a run of rows in them for as long as it exists, and only rows
/// with a change are written again.
/// </summary>
/// <param name="ctx">The renderer.</param>
/// <param name="largest">The most bytes a kernel reads of a buffer.</param>
/// <remarks>Render thread only, except <see cref="Update"/>. Allocation-free once its arrays and buffers have grown.</remarks>
internal sealed unsafe class GpuScene(IVulkanContext ctx, ulong largest) : IJobChunk, IDisposable
{
    internal const RenderInstanceFlags Drawn = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;

    // What depends on the view's camera, or dithers: in SceneCull.vk.comp's kOnCpu too, with two bits that no instance has any more.
    private const RenderInstanceFlags OnCpu = RenderInstanceFlags.Fades | RenderInstanceFlags.FacesCamera;

    private const int InitialRows = 1024;

    /// <summary>A staging buffer larger than twice this is for a world that was just loaded, and is not kept.</summary>
    private const ulong KeptStaging = 16 << 20;

    private const int Slots = IVulkanContext.MaxFramesInFlight;

    private readonly struct Copy(int chunk, int first, int rows, int staged)
    {
        public readonly int Chunk = chunk;
        public readonly int First = first; // of its part of _changedRows
        public readonly int Rows = rows; // of those, once they are listed, the ones that changed
        public readonly int Staged = staged; // the first of its rows in the staging buffer
    }

    // Whose row a place of the tables holds, and as of when (RenderInstance.Revision). The rows of a chunk are often others in the next frame, because instances
    // move from area to area.
    private readonly record struct Held(int Slot, ulong Revision);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ScatterPush(uint rows)
    {
        public readonly uint Rows = rows;
        public readonly uint Pad0, Pad1, Pad2;
    }

    private RenderWorld? _world;
    private int _rowVersion = -1;
    private int _listing;
    private GpuSceneChunk[] _chunks = []; // by Chunk.Id
    private readonly Dictionary<int, Stack<int>> _free = []; // by capacity: chunks have one of two
    private int _used;
    private int _capacity;
    private int _nextCapacity; // of larger tables that are being made; 0 for none
    private GpuBuffer? _nextBounds, _nextDetails, _nextModels;
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Slots];
    private readonly GpuBuffer?[] _moved = new GpuBuffer?[Slots];
    private Copy[] _copies = new Copy[64];
    private int[] _changedRows = new int[InitialRows];
    private Held[] _held = [];
    private bool _listsChanges; // what the jobs do now: list the rows that changed, or write them
    private readonly ComputeShader _scatter = Shader();
    private readonly DescriptorSet[] _sets = new DescriptorSet[Slots];
    private DescriptorPool _pool;
    private int _copyCount;
    private int _staged;
    private uint _frame;
    private GpuSceneRow* _target;
    private GpuSceneMatrix* _movedTarget;
    private bool _disposed;

    /// <summary>The tables, once <see cref="Upload"/> ran.</summary>
    public GpuBuffer? Bounds { get; private set; }

    public GpuBuffer? Details { get; private set; }

    public GpuBuffer? Models { get; private set; }

    /// <summary>The matrices before this frame's moves (<see cref="GpuSceneModel.Previous"/>), in the frame that is recorded.</summary>
    public GpuBuffer Moved => _moved[ctx.FrameSlot]!;

    /// <summary>How often larger tables were there when they were needed (tests).</summary>
    public int GrownAhead { get; private set; }

    /// <summary>Rows the last <see cref="Upload"/> wrote (tests).</summary>
    public int UploadedRows => _staged;

    /// <summary>Whether the GPU draws an instance with these flags of this set, when it is in view.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Draws(RenderInstanceFlags flags, in RenderSetInfo set) => (flags & (Drawn | OnCpu)) == Drawn && !set.OneByOne;

    /// <summary>Whether the GPU culls a drawn instance with these flags for shadow passes, when it casts.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Casts(RenderInstanceFlags flags) => (flags & (Drawn | OnCpu)) == Drawn;

    /// <summary>The frame of the last <see cref="Upload"/> (<see cref="IVulkanContext.FrameNumber"/>).</summary>
    public ulong UploadedFrame { get; private set; } = ulong.MaxValue;

    /// <summary>Gets ready for the chunks of <paramref name="world"/> as they are now. Then comes <see cref="Update"/> for each.</summary>
    /// <returns>False when it has more rows than a table can.</returns>
    public bool Begin(RenderWorld world)
    {
        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            Array.Fill(_held, new Held(-1, 0));
            _rowVersion = -1;
            _free.Clear();
            _used = 0;
            foreach (ref var chunk in _chunks.AsSpan())
            {
                chunk.First = -1;
                chunk.Reset();
            }
        }

        if (_rowVersion == world.RowVersion)
            return Fits;
        var rows = world.Rows;
        _rowVersion = world.RowVersion;
        _listing++;
        for (var c = 0; c < rows.Chunks; c++)
        {
            var chunk = world.ChunkAt(c).Chunk;
            if (chunk.Id >= _chunks.Length)
            {
                var length = _chunks.Length;
                Array.Resize(ref _chunks, Math.Max(chunk.Id + 2, length * 2)); // also the chunk the world keeps spare
                foreach (ref var added in _chunks.AsSpan(length))
                {
                    added.First = -1;
                    added.Reset();
                }
            }

            ref var known = ref _chunks[chunk.Id];
            known.Listed = _listing;
            if (known.First >= 0 && known.Capacity == chunk.Capacity)
                continue;
            Free(ref known);
            known.Capacity = chunk.Capacity;
            known.Reset();
        }

        foreach (ref var chunk in _chunks.AsSpan())
        {
            if (chunk.Listed == _listing || chunk.First < 0)
                continue;
            Free(ref chunk);
            chunk.Reset();
        }

        for (var c = 0; c < rows.Chunks; c++) // after the frees, whose places they can have
        {
            ref var chunk = ref _chunks[world.ChunkAt(c).Chunk.Id];
            if (chunk.First >= 0)
                continue;
            if (_free.TryGetValue(chunk.Capacity, out var free) && free.TryPop(out var first))
            {
                chunk.First = first;
                continue;
            }

            chunk.First = _used;
            _used += chunk.Capacity;
        }

        return Fits;
    }

    private bool Fits => (ulong)_used <= MaxRows;

    // The staging buffer may hold all of them.
    private ulong MaxRows => largest / GpuSceneRow.Size;

    /// <summary>Chunk <paramref name="chunk"/> of the world's rows, read again if it changed. Threads may each take different ones.</summary>
    public ref readonly GpuSceneChunk Update(int chunk, ulong tick, RenderSetInfo[] sets, int setChanges)
    {
        ref readonly var view = ref _world!.ChunkAt(chunk);
        ref var known = ref _chunks[view.Chunk.Id];
        known.Update(view, tick, sets, setChanges);
        return ref known;
    }

    /// <summary>Chunk <paramref name="chunk"/> of the world's rows as of its last <see cref="Update"/>.</summary>
    public ref readonly GpuSceneChunk At(int chunk) => ref _chunks[_world!.ChunkAt(chunk).Chunk.Id];

    /// <summary>
    /// Records the pass that brings the tables up to date, for compute passes after it; once a frame. The world's rows must be the ones of the last
    /// <see cref="Begin"/>; no render pass is active.
    /// </summary>
    public void Upload(CommandBuffer cb)
    {
        if (UploadedFrame == ctx.FrameNumber)
            return;
        UploadedFrame = ctx.FrameNumber;
        Grow(cb);
        ListChanges();
        var rows = (ulong)Math.Max(_staged, 1);
        var staging = Fit(ref _staging[ctx.FrameSlot], rows * GpuSceneRow.Size, BufferUsageFlags.StorageBufferBit); // the kernels read both as they are
        var moved = Fit(ref _moved[ctx.FrameSlot], rows * GpuSceneMatrix.Size, BufferUsageFlags.StorageBufferBit);
        if (_staged == 0)
            return;
        _frame = (uint)ctx.FrameNumber;
        _target = (GpuSceneRow*)staging.MappedPointer;
        _movedTarget = (GpuSceneMatrix*)moved.MappedPointer;
        Run();
        _target = null;
        _movedTarget = null;

        var kernel = _scatter.Kernel(ctx);
        if (_pool.Handle == 0)
        {
            _pool = kernel.CreatePool(Slots);
            for (var i = 0; i < Slots; i++)
                _sets[i] = kernel.AllocateSet(_pool);
        }

        var set = _sets[ctx.FrameSlot]; // no frame in flight reads it
        kernel.WriteSet(set, [staging.Handle, Bounds!.Handle, Details!.Handle, Models!.Handle]);
        ComputeBarriers.ComputeToCompute(ctx, cb); // last frame's reads and writes of the tables
        kernel.Bind(cb);
        kernel.BindSet(cb, set);
        kernel.Push(cb, new ScatterPush((uint)_staged));
        var groups = (uint)(_staged + GpuCull.RowsPerGroup - 1) / GpuCull.RowsPerGroup;
        ctx.Vk.CmdDispatch(cb, Math.Min(groups, GpuCull.GroupsPerRow), (groups + GpuCull.GroupsPerRow - 1) / GpuCull.GroupsPerRow, 1);
        ComputeBarriers.ComputeToCompute(ctx, cb);
    }

    private static ComputeShader Shader()
    {
        ComputeBufferSlot[] slots = [new("rows", 0, ReadOnly: true), new("bounds", 1, ReadOnly: false), new("details", 2, ReadOnly: false), new("models", 3, ReadOnly: false)];
        return new ComputeShader("Shaders/Mesh/SceneRows.vk.comp.spv", new ComputeShaderLayout(slots, sizeof(ScatterPush), GpuCull.RowsPerGroup, 1, 1), "SceneRows");
    }

    // The jobs, one for each chunk with a change.
    private void Run()
    {
        if (_copyCount == 1)
            Execute(0, 0); // not worth waking a worker for
        else if (_copyCount > 0)
            Jobs.Shared.Schedule(_copyCount, this, default, EngineMarkers.InstanceWrites).Complete();
    }

    private GpuBuffer Fit(ref GpuBuffer? buffer, ulong size, BufferUsageFlags usage)
    {
        if (buffer is not null && buffer.Size >= size && (buffer.Size <= KeptStaging * 2 || size > KeptStaging / 4))
            return buffer;
        buffer?.Dispose();
        return buffer = GpuBuffer.Create(ctx, Math.Max(Math.Max(size, Math.Min(size + size / 2, largest)), 64 << 10), usage, GpuMemoryUsage.Dynamic);
    }

    // Makes the tables as large as the places given away. What is in them moves along on the GPU: writing every row again would take tens of milliseconds. So does
    // making large buffers, so the next ones are made on a worker while there is still room.
    private void Grow(CommandBuffer cb)
    {
        if (Bounds is null)
        {
            _capacity = Math.Max(InitialRows, WithRoom(_used, 4));
            (Bounds, Details, Models) = (Table(GpuSceneBounds.Size), Table(GpuSceneDetail.Size), Table(GpuSceneModel.Size));
            _held = new Held[_capacity];
            Array.Fill(_held, new Held(-1, 0));
            return;
        }

        if (_used <= _capacity)
        {
            if (_nextCapacity == 0 && _used > _capacity / 10 * 9 && WithRoom(_capacity, 2) is var next && next > _capacity)
            {
                _nextCapacity = next;
                _nextBounds = Table(GpuSceneBounds.Size, ahead: true);
                _nextDetails = Table(GpuSceneDetail.Size, ahead: true);
                _nextModels = Table(GpuSceneModel.Size, ahead: true);
            }

            return;
        }

        if (_nextCapacity < _used) // more came at once than there was room for
        {
            DropNext();
            _nextCapacity = Math.Max(WithRoom(_capacity, 2), WithRoom(_used, 4));
        }
        else
        {
            GrownAhead++;
        }

        var before = _capacity;
        _capacity = _nextCapacity;
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
        Bounds = MoveTo(cb, Bounds, ref _nextBounds, before, GpuSceneBounds.Size);
        Details = MoveTo(cb, Details!, ref _nextDetails, before, GpuSceneDetail.Size);
        Models = MoveTo(cb, Models!, ref _nextModels, before, GpuSceneModel.Size);
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.ComputeShaderBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        _nextCapacity = 0;
        Array.Resize(ref _held, _capacity);
        Array.Fill(_held, new Held(-1, 0), before, _capacity - before);
    }

    // A quarter or a half more, as far as a buffer can be.
    private int WithRoom(int rows, int part) => Math.Max(rows, (int)Math.Min((ulong)rows + ((ulong)rows / (ulong)part), MaxRows));

    private GpuBuffer Table(int rowSize, bool ahead = false)
    {
        const BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
        var size = (ulong)(ahead ? _nextCapacity : _capacity) * (ulong)rowSize;
        return ahead ? GpuBuffer.CreateAhead(ctx, size, usage, GpuMemoryUsage.DeviceLocal) : GpuBuffer.Create(ctx, size, usage, GpuMemoryUsage.DeviceLocal);
    }

    private GpuBuffer MoveTo(CommandBuffer cb, GpuBuffer table, ref GpuBuffer? next, int rows, int rowSize)
    {
        var larger = next ?? Table(rowSize);
        next = null;
        larger.WaitUntilBound();
        var region = new BufferCopy { Size = (ulong)rows * (ulong)rowSize };
        ctx.Vk.CmdCopyBuffer(cb, table.Handle, larger.Handle, 1, in region);
        table.Dispose(); // once the GPU is done with it
        return larger;
    }

    private void DropNext()
    {
        _nextBounds?.Dispose();
        _nextDetails?.Dispose();
        _nextModels?.Dispose();
        _nextBounds = _nextDetails = _nextModels = null;
        _nextCapacity = 0;
    }

    private void ListChanges()
    {
        _copyCount = _staged = 0;
        var rows = 0;
        for (var c = 0; c < _world!.Rows.Chunks; c++)
        {
            ref var chunk = ref _chunks[_world.ChunkAt(c).Chunk.Id];
            if (!chunk.Changed)
                continue;
            chunk.Changed = false;
            if (_copyCount == _copies.Length)
                Array.Resize(ref _copies, _copies.Length * 2);
            _copies[_copyCount++] = new Copy(c, rows, chunk.Count, 0);
            rows += chunk.Count;
        }

        if (_changedRows.Length < rows)
            _changedRows = new int[_capacity];
        _listsChanges = true;
        Run();
        _listsChanges = false;
        foreach (ref var copy in _copies.AsSpan(0, _copyCount))
        {
            copy = new Copy(copy.Chunk, copy.First, copy.Rows, _staged);
            _staged += copy.Rows;
        }
    }

    /// <inheritdoc/>
    public void Execute(int chunk, int thread)
    {
        ref var copy = ref _copies[chunk];
        ref readonly var view = ref _world!.ChunkAt(copy.Chunk);
        var first = At(copy.Chunk).First;
        if (_listsChanges)
            copy = new Copy(copy.Chunk, copy.First, ListChanges(view, _held.AsSpan(first, copy.Rows), _changedRows.AsSpan(copy.First, copy.Rows)), 0);
        else
            Write(view, copy, first);
    }

    private static int ListChanges(in ChunkView view, Span<Held> held, Span<int> changed)
    {
        var instances = view.ReadColumn<RenderInstance>();
        var count = 0;
        for (var i = 0; i < held.Length; i++)
        {
            var now = new Held(instances[i].Slot, instances[i].Revision);
            if (held[i] == now)
                continue;
            held[i] = now;
            changed[count++] = i;
        }

        return count;
    }

    private void Write(in ChunkView view, in Copy copy, int first)
    {
        var instances = view.ReadColumn<RenderInstance>();
        var models = view.ReadColumn<RenderModel>();
        var before = view.ReadColumn<RenderPreviousModel>();
        var bounds = view.ReadColumn<RenderBounds>();
        var ranges = view.ReadColumn<RenderRange>();
        for (var k = 0; k < copy.Rows; k++)
        {
            var i = _changedRows[copy.First + k];
            var staged = copy.Staged + k;
            ref readonly var instance = ref instances[i];
            ref readonly var range = ref ranges[i];
            _target[staged] = new GpuSceneRow
            {
                Bounds = new GpuSceneBounds
                {
                    Lower = bounds[i].World.Min,
                    Set = instance.Set,
                    Upper = bounds[i].World.Max,
                    Flags = (uint)instance.Flags | (uint)instance.CasterLod << 16,
                },
                Model = new GpuSceneModel
                {
                    Model = new GpuSceneMatrix(models[i].Value),
                    ObjectId = instance.ObjectId,
                    MovedFrame = instance.MovedFrame,
                    Previous = (uint)(staged * GpuSceneMatrix.Words),
                    Set = instance.Set,
                },
                Detail = new GpuSceneDetail { Begin = range.Begin, End = range.End, LodBias = range.LodBias, MaxScale = range.MaxScale },
                Place = first + i,
            };
            if (instance.MovedFrame == _frame)
                _movedTarget[staged] = new GpuSceneMatrix(before[i].Value);
        }
    }

    private void Free(ref GpuSceneChunk chunk)
    {
        if (chunk.First < 0)
            return;
        if (!_free.TryGetValue(chunk.Capacity, out var free))
            _free.Add(chunk.Capacity, free = new Stack<int>());
        free.Push(chunk.First);
        chunk.First = -1;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_pool.Handle != 0)
            _scatter.Kernel(ctx).ReleasePool(_pool);
        _scatter.Dispose();
        Bounds?.Dispose();
        Details?.Dispose();
        Models?.Dispose();
        DropNext();
        foreach (var staging in _staging)
            staging?.Dispose();
        foreach (var moved in _moved)
            moved?.Dispose();
    }
}
