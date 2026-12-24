using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VkBufferHandle = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>A frustum's planes, normals inwards.</summary>
[InlineArray(6)]
internal struct GpuCullPlanes
{
    private Plane _first;
}

/// <summary>A corner of each decal's bounds (w unused).</summary>
[InlineArray(ShaderLimits.MaxDecals)]
internal struct GpuCullCorners
{
    private Vector4 _first;
}

/// <summary>The view a <see cref="GpuCull"/> tests against (<c>CullView</c> in <c>include/gpu_scene.slang</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuCullView
{
    public GpuCullPlanes Planes;
    public Vector3 Camera;
    public float LodPixelScale;
    public Vector3 Origin;
    public float LodThreshold;
    public uint Perspective;
    public uint Frame;
    public uint Decals;
    public uint Buckets;
    public uint WritesPrevious;
    public uint Pad0, Pad1, Pad2;
    public GpuCullCorners DecalLower, DecalUpper;
}

/// <summary>Up to <see cref="GpuCull.RowsPerGroup"/> rows next to each other in the scene's tables: a thread group's.</summary>
internal readonly record struct GpuCullGroup(int First, int Count);

/// <summary>Where a set's buckets are (<c>CullSet</c>): one per draw and level of detail.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuCullSet
{
    public int FirstBucket;
    public int Draws;
    public int Levels;
}

/// <summary>One draw of a set at one level of detail (<c>CullBucket</c>), an indirect draw of its own.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuCullBucket
{
    public uint IndexCount;
    public uint FirstIndex;
    public int VertexOffset;
    public float Error;
    public uint Decals;
}

/// <summary>The push block of the three kernels: how many groups, or buckets.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct GpuCullPush(uint count)
{
    public readonly uint Count = count;
    public readonly uint Pad0, Pad1, Pad2;
}

/// <summary>The kernels of <see cref="GpuCull"/> (<c>Assets/Shaders/Mesh/Scene*.vk.comp.slang</c>), shared by every view.</summary>
internal sealed class GpuCullKernels(IVulkanContext ctx) : IDisposable
{
    private readonly ComputeShader _cull = Shader("SceneCull", 7, 5, 6);
    private readonly ComputeShader _args = Shader("SceneArgs", 3, 1, 2);
    private readonly ComputeShader _instances = Shader("SceneInstances", 11, 8, 9, 10);

    /// <summary>The most storage buffers one of them binds.</summary>
    public const int StorageBuffers = 11;

    public ComputeKernel Cull => _cull.Kernel(ctx);
    public ComputeKernel Args => _args.Kernel(ctx);
    public ComputeKernel Instances => _instances.Kernel(ctx);

    private static ComputeShader Shader(string name, int buffers, params ReadOnlySpan<int> written)
    {
        var slots = new ComputeBufferSlot[buffers];
        for (var i = 0; i < buffers; i++)
            slots[i] = new ComputeBufferSlot($"b{i}", i, ReadOnly: !written.Contains(i));
        return new ComputeShader($"Shaders/Mesh/{name}.vk.comp.spv", new ComputeShaderLayout(slots, Unsafe.SizeOf<GpuCullPush>(), 64, 1, 1), name);
    }

    public void Dispose()
    {
        _cull.Dispose();
        _args.Dispose();
        _instances.Dispose();
    }
}

/// <summary>
/// Culls a <see cref="GpuScene"/> for one view on the GPU (#442, docs/rendering/gpu-scene.md). The CPU lists the chunks in view and
/// one bucket per draw and level of detail of the sets in them; three compute passes then test every instance and count it into
/// its buckets, give each bucket its places and its indirect draw, and write the instances there.
/// </summary>
/// <param name="ctx">The renderer.</param>
/// <param name="largest">The most bytes a kernel reads of a buffer.</param>
/// <remarks>Render thread only. Allocation-free once its arrays and buffers have grown.</remarks>
internal sealed unsafe class GpuCull(IVulkanContext ctx, ulong largest) : IDisposable
{
    /// <summary>SceneCull.vk.comp's kRows.</summary>
    public const int RowsPerGroup = 64;

    /// <summary>Bytes of a <c>VkDrawIndexedIndirectCommand</c>.</summary>
    public const int ArgsStride = 20;

    private const uint GroupsPerRow = 32768; // gpu_scene.slang's kGroupsPerRow

    private const int Slots = IVulkanContext.MaxFramesInFlight;
    private const int Kernels = 3;

    // Written by the CPU every frame: view, groups, sets, buckets.
    private const int Inputs = 4;

    private int[] _chunks = new int[64];
    private int _chunkCount;
    private int[] _rowsOfSet = []; // by set, while the view is built
    private int[] _setsInView = new int[16];
    private int _setsInViewCount;
    private GpuCullSet[] _sets = new GpuCullSet[64];
    private int _setCount;
    private GpuCullBucket[] _buckets = new GpuCullBucket[64];
    private int _groupCount;
    private int _places;
    private bool _previous;

    private readonly GpuBuffer?[] _inputs = new GpuBuffer?[Slots * Inputs];
    private GpuBuffer? _seen, _counts;
    private readonly DescriptorSet[] _descriptors = new DescriptorSet[Slots * Kernels];
    private DescriptorPool _pool;
    private GpuCullKernels? _poolOf;
    private bool _disposed;

    /// <summary>The indirect draws, one per bucket, and the instances they draw. Valid for the view once buckets were added.</summary>
    public GpuBuffer? Args { get; private set; }

    public GpuBuffer? Instances { get; private set; }

    /// <summary>Last frame's matrices of the <see cref="Instances"/>, at the same places; null when the view does not need them.</summary>
    public GpuBuffer? PreviousInstances { get; private set; }

    /// <summary>Buckets of the view being built.</summary>
    public int BucketCount { get; private set; }

    /// <summary>The sets of the chunks in view, and with <see cref="RowsOf"/> how many instances each may show.</summary>
    public ReadOnlySpan<int> SetsInView => _setsInView.AsSpan(0, _setsInViewCount);

    public int RowsOf(int set) => _rowsOfSet[set];

    /// <summary>Instances the passes test for the view.</summary>
    public int Tested { get; private set; }

    /// <summary>Starts a view of a world whose sets have places below <paramref name="sets"/>.</summary>
    public void Begin(int sets)
    {
        _chunkCount = _setsInViewCount = BucketCount = _groupCount = _places = Tested = 0;
        _setCount = sets;
        if (_rowsOfSet.Length < sets)
        {
            _rowsOfSet = new int[Math.Max(sets, _rowsOfSet.Length * 2)];
            _sets = new GpuCullSet[_rowsOfSet.Length];
        }

        Array.Clear(_rowsOfSet, 0, sets);
        Array.Clear(_sets, 0, sets); // a set that is not in the view, or that the CPU draws, has no buckets
    }

    /// <summary>Adds a chunk that is at least partly in view; <paramref name="chunk"/> is its place in the world's rows.</summary>
    public void Add(int chunk, in GpuSceneChunk known)
    {
        if (_chunkCount == _chunks.Length)
            Array.Resize(ref _chunks, _chunks.Length * 2);
        _chunks[_chunkCount++] = chunk;
        _groupCount += (known.Count + RowsPerGroup - 1) / RowsPerGroup;
        Tested += known.GpuRows;
        var sets = known.Sets;
        var rows = known.RowsOfSets;
        for (var i = 0; i < sets.Length; i++)
        {
            if (_rowsOfSet[sets[i]] == 0)
            {
                if (_setsInViewCount == _setsInView.Length)
                    Array.Resize(ref _setsInView, _setsInView.Length * 2);
                _setsInView[_setsInViewCount++] = sets[i];
            }

            _rowsOfSet[sets[i]] += rows[i];
        }
    }

    /// <summary>Gives <paramref name="set"/> its buckets, all empty; returns them: <paramref name="levels"/> for each draw after the other.</summary>
    public Span<GpuCullBucket> AddSet(int set, int draws, int levels)
    {
        var first = BucketCount;
        BucketCount += draws * levels;
        if (BucketCount > _buckets.Length)
            Array.Resize(ref _buckets, Math.Max(BucketCount, _buckets.Length * 2));
        _sets[set] = new GpuCullSet { FirstBucket = first, Draws = draws, Levels = levels };
        _places += _rowsOfSet[set] * draws;
        return _buckets.AsSpan(first, draws * levels);
    }

    /// <summary>Creates the buffers the view's draws refer to. After the last <see cref="AddSet"/>.</summary>
    /// <param name="previous">The view has a depth prepass, which reads last frame's matrices.</param>
    /// <returns>False when a buffer would be too large; the view has no buckets then.</returns>
    public bool End(bool previous)
    {
        _previous = previous;
        if ((ulong)_places * MeshInstanceData.Size > largest)
        {
            Begin(0);
            return false;
        }

        if (BucketCount == 0)
            return true;
        Args = Fit(Args, (ulong)BucketCount * ArgsStride, BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferSrcBit);
        Instances = Fit(Instances, (ulong)_places * MeshInstanceData.Size, BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit);
        if (previous)
        {
            PreviousInstances = Fit(PreviousInstances, (ulong)_places * MeshInstanceData.Size, BufferUsageFlags.VertexBufferBit);
        }
        else
        {
            PreviousInstances?.Dispose();
            PreviousInstances = null;
        }

        _seen = Fit(_seen, (ulong)_groupCount * RowsPerGroup * sizeof(float), 0);
        _counts = Fit(_counts, ((ulong)BucketCount + 1) * sizeof(uint), 0);
        return true;
    }

    /// <summary>
    /// Records the three passes. The scene's tables are up to date (<see cref="GpuScene.Upload"/>), its world has the rows the view was built
    /// from, and no render pass is active.
    /// </summary>
    public void Record(CommandBuffer cb, GpuScene scene, GpuCullKernels kernels, ref GpuCullView view)
    {
        if (BucketCount == 0)
            return;
        view.Frame = (uint)ctx.FrameNumber;
        view.Buckets = (uint)BucketCount;
        view.WritesPrevious = _previous ? 1u : 0u;
        var input = _inputs.AsSpan(ctx.FrameSlot * Inputs, Inputs);
        Write(ref input[0], new ReadOnlySpan<GpuCullView>(in view));
        WriteGroups(ref input[1], scene);
        Write(ref input[2], _sets.AsSpan(0, _setCount));
        Write(ref input[3], _buckets.AsSpan(0, BucketCount));

        if (_poolOf is null)
        {
            _poolOf = kernels;
            _pool = CreatePool(kernels);
        }

        // No frame in flight reads this slot's sets. The buffers may be others than two frames ago.
        var sets = _descriptors.AsSpan(ctx.FrameSlot * Kernels, Kernels);
        VkBufferHandle inView = input[0]!.Handle, groups = input[1]!.Handle, setTable = input[2]!.Handle, buckets = input[3]!.Handle;
        VkBufferHandle bounds = scene.Bounds!.Handle, seen = _seen!.Handle, counts = _counts!.Handle, instances = Instances!.Handle;
        kernels.Cull.WriteSet(sets[0], [inView, groups, setTable, buckets, bounds, seen, counts]);
        kernels.Args.WriteSet(sets[1], [buckets, counts, Args!.Handle]);
        kernels.Instances.WriteSet(sets[2], [inView, groups, setTable, buckets, bounds, scene.Models!.Handle, scene.Moved.Handle, seen, counts, instances,
            PreviousInstances?.Handle ?? _counts.Handle]); // the kernel does not write it then

        // Last frame's passes and draws are done with the buffers.
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.AllCommandsBit, AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
            PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.TransferWriteBit | AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        ctx.Vk.CmdFillBuffer(cb, _counts.Handle, 0, ((ulong)BucketCount + 1) * sizeof(uint), 0);
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

        DispatchGroups(cb, kernels.Cull, sets[0]);
        ComputeBarriers.ComputeToCompute(ctx, cb);

        kernels.Args.Bind(cb);
        kernels.Args.BindSet(cb, sets[1]);
        kernels.Args.Push(cb, new GpuCullPush((uint)BucketCount));
        ctx.Vk.CmdDispatch(cb, (uint)(BucketCount + 63) / 64, 1, 1);
        ComputeBarriers.ComputeToCompute(ctx, cb);

        DispatchGroups(cb, kernels.Instances, sets[2]);
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
            PipelineStageFlags.VertexInputBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            AccessFlags.VertexAttributeReadBit | AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit);
    }

    private void DispatchGroups(CommandBuffer cb, ComputeKernel kernel, DescriptorSet set)
    {
        var groups = (uint)_groupCount;
        kernel.Bind(cb);
        kernel.BindSet(cb, set);
        kernel.Push(cb, new GpuCullPush(groups));
        ctx.Vk.CmdDispatch(cb, Math.Min(groups, GroupsPerRow), (groups + GroupsPerRow - 1) / GroupsPerRow, 1);
    }

    private void WriteGroups(ref GpuBuffer? buffer, GpuScene scene)
    {
        buffer = Fit(buffer, (ulong)_groupCount * (ulong)sizeof(GpuCullGroup), BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
        var target = (GpuCullGroup*)buffer.MappedPointer;
        foreach (var index in _chunks.AsSpan(0, _chunkCount))
        {
            ref readonly var chunk = ref scene.At(index);
            for (var row = 0; row < chunk.Count; row += RowsPerGroup)
                *target++ = new GpuCullGroup(chunk.First + row, Math.Min(RowsPerGroup, chunk.Count - row));
        }
    }

    private void Write<T>(ref GpuBuffer? buffer, ReadOnlySpan<T> data)
        where T : unmanaged
    {
        buffer = Fit(buffer, (ulong)data.Length * (ulong)sizeof(T), BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
        buffer.Write(data);
    }

    private GpuBuffer Fit(GpuBuffer? buffer, ulong size, BufferUsageFlags usage, GpuMemoryUsage memory = GpuMemoryUsage.DeviceLocal)
    {
        if (buffer is not null && buffer.Size >= size)
            return buffer;
        var grown = Math.Max(size, Math.Min((buffer?.Size ?? 0) * 3 / 2, largest));
        buffer?.Dispose(); // held until the frames that use it are done
        return GpuBuffer.Create(ctx, Math.Max(grown, 256), usage | BufferUsageFlags.StorageBufferBit, memory);
    }

    private DescriptorPool CreatePool(GpuCullKernels kernels)
    {
        ReadOnlySpan<DescriptorPoolSize> sizes = [new() { Type = DescriptorType.StorageBuffer, DescriptorCount = Slots * Kernels * GpuCullKernels.StorageBuffers }];
        var pool = PipelineBuilder.CreatePool(ctx, Slots * Kernels, sizes, "GPU cull");
        for (var slot = 0; slot < Slots; slot++)
        {
            _descriptors[slot * Kernels] = kernels.Cull.AllocateSet(pool);
            _descriptors[slot * Kernels + 1] = kernels.Args.AllocateSet(pool);
            _descriptors[slot * Kernels + 2] = kernels.Instances.AllocateSet(pool);
        }

        return pool;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _poolOf?.Cull.ReleasePool(_pool);
        foreach (var input in _inputs)
            input?.Dispose();
        _seen?.Dispose();
        _counts?.Dispose();
        Args?.Dispose();
        Instances?.Dispose();
        PreviousInstances?.Dispose();
    }
}
