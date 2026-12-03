using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// One compute shader with a set 0 of N storage buffers and an optional push-constant block: its set layout, pipeline
/// layout, lazily created pipeline (through <see cref="IVulkanContext.Pipelines"/>), descriptor sets and dispatch
/// (spike/crowd-1m: generalised from <see cref="MeshSkinner"/>, ADR 0207, which now uses it). Render thread only;
/// recording allocates nothing.
/// </summary>
internal sealed unsafe class ComputeKernel : IDisposable
{
    private readonly IVulkanContext _ctx;
    private readonly string _shader;
    private readonly string _name;
    private readonly uint _pushSize;
    private readonly int _bindings;
    private Pipeline _pipeline;
    private bool _disposed;

    private static readonly nint EntryPoint = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main"); // process lifetime

    /// <param name="shader">The SPIR-V's content path, e.g. <c>Shaders/Skinning/Skin.vk.comp.spv</c>.</param>
    /// <param name="storageBuffers">Set 0's bindings 0..n-1, all storage buffers.</param>
    /// <param name="pushSize">Push-constant bytes (multiple of 4; 0 for none).</param>
    public ComputeKernel(IVulkanContext ctx, string shader, int storageBuffers, uint pushSize, string name)
    {
        _ctx = ctx;
        _shader = shader;
        _name = name;
        _pushSize = pushSize;
        _bindings = storageBuffers;
        Span<DescriptorSetLayoutBinding> bindings = stackalloc DescriptorSetLayoutBinding[storageBuffers];
        for (var i = 0; i < storageBuffers; i++)
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit,
            };
        SetLayout = PipelineBuilder.CreateSetLayout(ctx, bindings, name + " set 0");
        Layout = PipelineBuilder.CreateLayout(ctx, [SetLayout], pushSize, ShaderStageFlags.ComputeBit, name);
    }

    public DescriptorSetLayout SetLayout { get; }

    public PipelineLayout Layout { get; }

    /// <summary>A pool for <paramref name="sets"/> of this kernel's sets (release it with <see cref="ReleasePool"/>).</summary>
    public DescriptorPool CreatePool(int sets)
    {
        ReadOnlySpan<DescriptorPoolSize> sizes = [new() { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(_bindings * sets) }];
        return PipelineBuilder.CreatePool(_ctx, (uint)sets, sizes, _name);
    }

    public DescriptorSet AllocateSet(DescriptorPool pool) => PipelineBuilder.AllocateSet(_ctx, pool, SetLayout, _name);

    /// <summary>Points <paramref name="set"/>'s bindings 0..n-1 at whole buffers.</summary>
    public void WriteSet(DescriptorSet set, ReadOnlySpan<GpuBuffer> buffers)
    {
        var infos = stackalloc DescriptorBufferInfo[buffers.Length];
        for (var i = 0; i < buffers.Length; i++)
            infos[i] = new DescriptorBufferInfo { Buffer = buffers[i].Handle, Offset = 0, Range = Vk.WholeSize };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = (uint)buffers.Length,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = infos,
        };
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
    }

    public void ReleasePool(DescriptorPool pool)
    {
        if (pool.Handle != 0)
            _ctx.Deletions.Enqueue(GpuDeletion.Of(pool));
    }

    /// <summary>Binds the pipeline (no render pass active).</summary>
    public void Bind(CommandBuffer cb) => _ctx.Vk.CmdBindPipeline(cb, PipelineBindPoint.Compute, Pipeline);

    public void BindSet(CommandBuffer cb, DescriptorSet set) =>
        _ctx.Vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Compute, Layout, 0, 1, &set, 0, null);

    public void Push<T>(CommandBuffer cb, in T constants) where T : unmanaged
    {
        fixed (T* p = &constants)
            _ctx.Vk.CmdPushConstants(cb, Layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(T), p);
    }

    public void Dispatch(CommandBuffer cb, uint groupsX, uint groupsY = 1, uint groupsZ = 1) =>
        _ctx.Vk.CmdDispatch(cb, groupsX, groupsY, groupsZ);

    /// <summary>A global memory barrier between two stages (one call, no allocation).</summary>
    public static void Barrier(IVulkanContext ctx, CommandBuffer cb, PipelineStageFlags src, AccessFlags srcAccess,
        PipelineStageFlags dst, AccessFlags dstAccess)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>An execution-only barrier (write-after-read hazards).</summary>
    public static void ExecutionBarrier(IVulkanContext ctx, CommandBuffer cb, PipelineStageFlags src, PipelineStageFlags dst) =>
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 0, null, 0, null, 0, null);

    private Pipeline Pipeline
    {
        get
        {
            if (_pipeline.Handle != 0)
                return _pipeline;
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = _ctx.Shaders.Get(_shader),
                    PName = (byte*)EntryPoint,
                },
                Layout = Layout,
            };
            _ctx.Pipelines.CompletePendingLoad(wait: false);
            _ctx.Vk.CreateComputePipelines(_ctx.Device, _ctx.Pipelines.Handle, 1, in info, null, out _pipeline)
                .Check($"vkCreateComputePipelines ({_name})");
            return _pipeline;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_pipeline.Handle != 0)
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_pipeline));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(Layout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(SetLayout));
    }
}
