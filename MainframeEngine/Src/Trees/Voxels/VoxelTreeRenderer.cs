using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>A renderer that may be able to run 64-bit atomics on buffers.</summary>
internal interface IAtomic64Host
{
    /// <summary>Whether kernels can (<c>shaderInt64</c> and <c>shaderBufferInt64Atomics</c>). <c>MAINFRAME_NO_ATOMIC64=1</c> says no, to test the other path.</summary>
    bool HasBufferAtomic64 { get; }
}

/// <summary>
/// Draws the trees that are cubes (docs/worlds/voxel-trees.md) in the main view. A compute kernel writes the nearest cube of every pixel and its depth into a buffer; a
/// fullscreen triangle in the depth prepass takes the depths into the scene, and one in the scene pass lights the pixels that no mesh hides. So it costs about as much as there are
/// cubes and pixels, not triangles. Recording allocates nothing.
/// </summary>
internal sealed unsafe class VoxelTreeRenderer : IDisposable
{
    private const int Bindings = 3; // cubes, trees, pixels: as in the shaders

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public Matrix4x4 ViewProjection;
        public Vector2 Viewport;
        public float Scale;
        public uint Tree;
        public uint Pass;
    }

    private sealed class Slot
    {
        public required GpuBuffer Trees;
        public DescriptorSet Compute;
        public DescriptorSet Draw;
        public int Written = -1; // the generation of the buffers its sets have
    }

    private readonly IVulkanContext _ctx;
    private readonly IShadowDescriptors _shadows;
    private readonly ComputeShader _shader;
    private readonly ComputeKernel _kernel;
    private readonly DescriptorPool _computePool, _drawPool;
    private readonly DescriptorSetLayout _drawSet;
    private readonly PipelineLayout _depthLayout, _colorLayout;
    private readonly Pipeline _depth, _color;
    private readonly Slot[] _slots;
    private readonly Dictionary<TreeVoxels, uint> _first = new(ReferenceEqualityComparer.Instance); // of each, its first cube in _cubes
    private readonly VoxelTreePlan _plan = new();
    private GpuBuffer? _cubes;
    private GpuBuffer? _pixels;
    private readonly int _passes;
    private int _generation;
    private object _known = new(); // another one for every content of _first
    private ulong _recorded = ulong.MaxValue; // the frame that has something to draw
    private bool _disposed;

    public VoxelTreeRenderer(IVulkanContext ctx, ShadowSystem? shadows)
    {
        _ctx = ctx;
        _shadows = ShadowFallback.Resolve(shadows, ctx);
        var atomic64 = ctx is IAtomic64Host { HasBufferAtomic64: true };
        _passes = atomic64 ? 1 : 2;
        _shader = new ComputeShader(atomic64 ? "Shaders/Voxels/VoxelTrees64.vk.comp.spv" : "Shaders/Voxels/VoxelTrees.vk.comp.spv", new ComputeShaderLayout(
            [new ComputeBufferSlot("cubes", 0, ReadOnly: true), new ComputeBufferSlot("trees", 1, ReadOnly: true),
             new ComputeBufferSlot("pixels", 2, ReadOnly: false)], sizeof(Push), 64, 1, 1), "voxel trees");
        _kernel = _shader.Kernel(ctx);

        Span<DescriptorSetLayoutBinding> bindings = stackalloc DescriptorSetLayoutBinding[Bindings];
        for (var i = 0; i < Bindings; i++)
            bindings[i] = new DescriptorSetLayoutBinding { Binding = (uint)i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        _drawSet = PipelineBuilder.CreateSetLayout(ctx, bindings, "voxel trees");
        var frames = IVulkanContext.MaxFramesInFlight;
        _computePool = _kernel.CreatePool(frames);
        _drawPool = PipelineBuilder.CreatePool(ctx, (uint)frames, [new() { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(Bindings * frames) }], "voxel trees");
        _slots = new Slot[frames];
        for (var i = 0; i < frames; i++)
        {
            _slots[i] = new Slot
            {
                Trees = GpuBuffer.Create(ctx, (ulong)(VoxelTreePlan.MaxTrees * sizeof(VoxelTreeRow)), BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic),
                Compute = _kernel.AllocateSet(_computePool),
                Draw = PipelineBuilder.AllocateSet(ctx, _drawPool, _drawSet, "voxel trees"),
            };
        }

        const string vertex = "Shaders/Voxels/VoxelTrees.vk.vert.spv";
        _depthLayout = ctx.Frame.CreatePipelineLayout(null, [_drawSet], "voxel trees (depth)");
        _colorLayout = ctx.Frame.CreatePipelineLayout(_shadows, [_drawSet], "voxel trees");
        _depth = PipelineBuilder.Create(ctx, new PipelineState { DepthTest = true, DepthWrite = true }, _depthLayout, ((IPostProcessHost)ctx).PrepassRenderPass,
            vertex, "Shaders/Voxels/VoxelTreesDepth.vk.frag.spv", [], [], "voxel trees (depth)");
        _color = PipelineBuilder.Create(ctx, new PipelineState { DepthTest = true, DepthCompare = CompareOp.Equal }, _colorLayout, ctx.RenderPass,
            vertex, "Shaders/Voxels/VoxelTrees.vk.frag.spv", [], [], "voxel trees");
    }

    /// <summary>The trees of the last frame, for tests and statistics.</summary>
    public VoxelTreePlan Plan => _plan;

    /// <summary>Uploads the cubes of <paramref name="forests"/>, which happens when there is a tree in them it has not met. Before the frame records.</summary>
    public void Prepare(List<VoxelForest> forests)
    {
        if (HasAll(forests))
            return;
        _first.Clear();
        _known = new object();
        var words = 0L;
        var limit = (long)((_ctx as IGpuSceneHost)?.MaxGpuSceneBuffer is > 0 and var most ? most : 1UL << 27) / sizeof(uint);
        var data = new List<uint[]>();
        foreach (var forest in forests)
        {
            foreach (var batch in forest.Stand.Voxels)
            {
                var cubes = batch.Voxels.Data;
                if (cubes.Length == 0 || _first.ContainsKey(batch.Voxels))
                    continue;
                if (words + cubes.Length > limit)
                {
                    Log.Warning($"[Trees] The device cannot hold the voxels of all trees ({limit * sizeof(uint) >> 20} MB): some are not drawn from far.");
                    _first.Add(batch.Voxels, uint.MaxValue);
                    continue;
                }

                _first.Add(batch.Voxels, (uint)(words / 2));
                words += cubes.Length;
                data.Add(cubes);
            }
        }

        _cubes?.Dispose();
        _cubes = null;
        _generation++;
        if (words == 0)
            return;
        _cubes = GpuBuffer.Create(_ctx, (ulong)words * sizeof(uint), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
        var at = 0UL;
        foreach (var cubes in data)
        {
            _cubes.Upload(MemoryMarshal.AsBytes<uint>(cubes), at);
            at += (ulong)cubes.Length * sizeof(uint);
        }

        Log.Debug($"[Trees] The voxels of {data.Count} trees: {words * sizeof(uint) >> 20} MB, drawn in {_passes} run(s).");
    }

    private bool HasAll(List<VoxelForest> forests)
    {
        foreach (ref readonly var forest in CollectionsMarshal.AsSpan(forests))
        {
            if (ReferenceEquals(forest.Stand.VoxelsKnownTo, _known))
                continue;
            foreach (var batch in CollectionsMarshal.AsSpan(forest.Stand.Voxels))
            {
                if (batch.Voxels.Data.Length > 0 && !_first.ContainsKey(batch.Voxels))
                    return false;
            }

            forest.Stand.VoxelsKnownTo = _known;
        }

        return true;
    }

    /// <summary>Draws the trees that <paramref name="camera"/> sees into the buffer. The frame's camera is written; no render pass is active.</summary>
    public void Record(World3D world, ICamera camera, CommandBuffer cb)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cubes is null || world.VoxelForests.Count == 0)
            return;
        var frame = _ctx.Frame;
        var extent = frame.Extent;
        var projection = camera.ProjectionMatrix;
        var pixels = 0.5f * extent.Height * MathF.Abs(projection.M22);
        _plan.Build(world.VoxelForests, _first, camera.Position, new Frustum(camera.ViewMatrix * projection), pixels, frame.Origin);
        var rows = _plan.Rows;
        if (rows.IsEmpty)
            return;

        using var zone = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelTrees);
        var slot = _slots[_ctx.FrameSlot];
        Resize((ulong)extent.Width * extent.Height * sizeof(ulong));
        Bind(slot);
        slot.Trees.Write(rows);

        // Last frame's draws are done with the buffer, and it is empty.
        var vk = _ctx.Vk;
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit);
        vk.CmdFillBuffer(cb, _pixels!.Handle, 0, Vk.WholeSize, 0);
        ComputeBarriers.BeforeCompute(_ctx, cb);

        _kernel.Bind(cb);
        _kernel.BindSet(cb, slot.Compute);
        var push = new Push { ViewProjection = frame.CurrentViewProjection, Viewport = new Vector2(extent.Width, extent.Height), Scale = pixels };
        for (push.Pass = 0; push.Pass < _passes; push.Pass++)
        {
            for (var i = 0; i < rows.Length; i++)
            {
                push.Tree = (uint)i;
                _kernel.Push(cb, push);
                vk.CmdDispatch(cb, (rows[i].Count + 63) / 64, 1, 1);
            }

            if (push.Pass + 1 < _passes)
                ComputeBarriers.ComputeToCompute(_ctx, cb);
        }

        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.FragmentShaderBit, AccessFlags.ShaderReadBit);
        _recorded = _ctx.FrameNumber;
    }

    /// <summary>Their depth and motion, in the depth prepass after the meshes.</summary>
    public void DrawDepth(CommandBuffer cb) => Fullscreen(cb, _depth, _depthLayout, null, 1);

    /// <summary>Their colour, in the scene pass that has the prepass's depth.</summary>
    public void Draw(CommandBuffer cb) => Fullscreen(cb, _color, _colorLayout, _shadows, 2);

    private void Fullscreen(CommandBuffer cb, Pipeline pipeline, PipelineLayout layout, IShadowDescriptors? shadows, uint index)
    {
        if (_recorded != _ctx.FrameNumber)
            return;
        var vk = _ctx.Vk;
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
        PipelineBuilder.SetViewport(vk, cb, _ctx.Frame.Extent, flipY: true);
        _ctx.Frame.Bind(cb, layout, shadows);
        var set = _slots[_ctx.FrameSlot].Draw;
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, index, 1, &set, 0, null);
        vk.CmdDraw(cb, 3, 1, 0, 0);
    }

    private void Resize(ulong size)
    {
        if (_pixels?.Size == size)
            return;
        _pixels?.Dispose();
        _pixels = GpuBuffer.Create(_ctx, size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
        _generation++;
    }

    // The frame that last used the slot has finished, so its sets can be written.
    private void Bind(Slot slot)
    {
        if (slot.Written == _generation)
            return;
        slot.Written = _generation;
        ReadOnlySpan<Silk.NET.Vulkan.Buffer> buffers = [_cubes!.Handle, slot.Trees.Handle, _pixels!.Handle];
        _kernel.WriteSet(slot.Compute, buffers);
        for (var i = 0; i < buffers.Length; i++)
            PipelineBuilder.WriteStorageBuffer(_ctx, slot.Draw, (uint)i, new DescriptorBufferInfo { Buffer = buffers[i], Range = Vk.WholeSize });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cubes?.Dispose();
        _pixels?.Dispose();
        foreach (var slot in _slots)
            slot.Trees.Dispose();
        var deletions = _ctx.Deletions;
        deletions.Enqueue(GpuDeletion.Of(_depth));
        deletions.Enqueue(GpuDeletion.Of(_color));
        deletions.Enqueue(GpuDeletion.Of(_depthLayout));
        deletions.Enqueue(GpuDeletion.Of(_colorLayout));
        deletions.Enqueue(GpuDeletion.Of(_drawPool));
        deletions.Enqueue(GpuDeletion.Of(_drawSet));
        _kernel.ReleasePool(_computePool);
        _shader.Dispose();
    }
}
