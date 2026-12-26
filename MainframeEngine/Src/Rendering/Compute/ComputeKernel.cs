using Silk.NET.Vulkan;
using VkBufferHandle = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>
/// A <see cref="ComputeShader"/>'s Vulkan objects: set 0's layout (its storage buffers and textures at their bindings), the pipeline
/// layout (the push block), the pipeline (through <see cref="IVulkanContext.Pipelines"/>), and the set pool and
/// writes its passes use. Generalised from <see cref="MeshSkinner"/>'s own code (ADR 0207) in the crowd spike. Render
/// thread only; recording allocates nothing.
/// </summary>
internal sealed unsafe class ComputeKernel : IDisposable
{
    private static readonly nint EntryPoint = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main"); // process lifetime

    private readonly IVulkanContext _ctx;
    private readonly ComputeShader _shader;
    private Pipeline _pipeline;
    private bool _disposed;

    public ComputeKernel(IVulkanContext ctx, ComputeShader shader)
    {
        _ctx = ctx;
        _shader = shader;
        var slots = shader.Layout.Buffers;
        var textures = shader.Layout.Textures;
        Span<DescriptorSetLayoutBinding> bindings = stackalloc DescriptorSetLayoutBinding[slots.Count + textures.Count + (shader.ReadsImage ? 1 : 0)];
        for (var i = 0; i < slots.Count; i++)
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)slots[i].Binding,
                DescriptorType = DescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit,
            };
        for (var i = 0; i < textures.Count; i++)
            bindings[slots.Count + i] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)textures[i].Binding,
                DescriptorType = DescriptorType.StorageImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit,
            };
        if (shader.ReadsImage)
            bindings[slots.Count + textures.Count] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)slots.Count,
                DescriptorType = DescriptorType.SampledImage,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit,
            };
        SetLayout = PipelineBuilder.CreateSetLayout(ctx, bindings, shader.Name + " set 0");
        Layout = PipelineBuilder.CreateLayout(ctx, [SetLayout], (uint)shader.Layout.PushSize, ShaderStageFlags.ComputeBit, shader.Name);
    }

    public DescriptorSetLayout SetLayout { get; }

    public PipelineLayout Layout { get; }

    public uint PushSize => (uint)_shader.Layout.PushSize;

    /// <summary>A pool for <paramref name="sets"/> of this kernel's sets (release it with <see cref="ReleasePool"/>).</summary>
    public DescriptorPool CreatePool(int sets)
    {
        var buffers = Math.Max(1, _shader.Layout.Buffers.Count);
        var textures = Math.Max(1, _shader.Layout.Textures.Count);
        ReadOnlySpan<DescriptorPoolSize> sizes =
        [
            new() { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(buffers * sets) },
            new() { Type = DescriptorType.SampledImage, DescriptorCount = (uint)sets },
            new() { Type = DescriptorType.StorageImage, DescriptorCount = (uint)(textures * sets) },
        ];
        return PipelineBuilder.CreatePool(_ctx, (uint)sets, sizes, _shader.Name);
    }

    public DescriptorSet AllocateSet(DescriptorPool pool) => PipelineBuilder.AllocateSet(_ctx, pool, SetLayout, _shader.Name);

    /// <summary>Points the layout's slot <c>i</c> of <paramref name="set"/> at the whole of <paramref name="buffers"/>[i].</summary>
    public void WriteSet(DescriptorSet set, ReadOnlySpan<VkBufferHandle> buffers)
    {
        var slots = _shader.Layout.Buffers;
        var infos = stackalloc DescriptorBufferInfo[buffers.Length];
        var writes = stackalloc WriteDescriptorSet[buffers.Length];
        for (var i = 0; i < buffers.Length; i++)
        {
            infos[i] = new DescriptorBufferInfo { Buffer = buffers[i], Offset = 0, Range = Vk.WholeSize };
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = (uint)slots[i].Binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &infos[i],
            };
        }

        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)buffers.Length, writes, 0, null);
    }

    /// <summary>Points the layout's texture slot <c>i</c> of <paramref name="set"/> at <paramref name="views"/>[i], in the layout kernels write.</summary>
    public void WriteTextures(DescriptorSet set, ReadOnlySpan<ImageView> views)
    {
        var slots = _shader.Layout.Textures;
        var infos = stackalloc DescriptorImageInfo[views.Length];
        var writes = stackalloc WriteDescriptorSet[views.Length];
        for (var i = 0; i < views.Length; i++)
        {
            infos[i] = new DescriptorImageInfo { ImageView = views[i], ImageLayout = ImageLayout.General };
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = (uint)slots[i].Binding,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &infos[i],
            };
        }

        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)views.Length, writes, 0, null);
    }

    /// <summary>Points the image of <paramref name="set"/> (<see cref="ComputeShader.ReadsImage"/>) at <paramref name="view"/>.</summary>
    public void WriteImage(DescriptorSet set, ImageView view, ImageLayout layout)
    {
        var info = new DescriptorImageInfo { ImageView = view, ImageLayout = layout };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = (uint)_shader.Layout.Buffers.Count,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &info,
        };
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
    }

    public void ReleasePool(DescriptorPool pool)
    {
        if (pool.Handle != 0)
            _ctx.Deletions.Enqueue(GpuDeletion.Of(pool));
    }

    /// <summary>Binds the pipeline (no render pass active).</summary>
    public void Bind(CommandBuffer cb) => _ctx.Vk.CmdBindPipeline(cb, PipelineBindPoint.Compute, _pipeline);

    public void BindSet(CommandBuffer cb, DescriptorSet set) =>
        _ctx.Vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Compute, Layout, 0, 1, &set, 0, null);

    public void Push(CommandBuffer cb, void* data, uint size) =>
        _ctx.Vk.CmdPushConstants(cb, Layout, ShaderStageFlags.ComputeBit, 0, size, data);

    public void Push<T>(CommandBuffer cb, in T constants) where T : unmanaged
    {
        fixed (T* p = &constants)
            Push(cb, p, (uint)sizeof(T));
    }

    /// <summary>Creates the pipeline (load time; the render server calls it when a pass using the kernel is added).</summary>
    public void CreatePipeline()
    {
        if (_pipeline.Handle != 0)
            return;
        var info = new ComputePipelineCreateInfo
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = _ctx.Shaders.Get(_shader.SpvPath),
                PName = (byte*)EntryPoint,
            },
            Layout = Layout,
        };
        _ctx.Pipelines.CompletePendingLoad(wait: false);
        _ctx.Vk.CreateComputePipelines(_ctx.Device, _ctx.Pipelines.Handle, 1, in info, null, out _pipeline)
            .Check($"vkCreateComputePipelines ({_shader.Name})");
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

/// <summary>
/// The compute barriers (docs/shaders/compute.md#barriers): core <c>vkCmdPipelineBarrier</c> with one global memory barrier,
/// no synchronization2 (ADR 0285's baseline). One call each, no allocation.
/// </summary>
internal static unsafe class ComputeBarriers
{
    /// <summary>Everything a later pass, draw, indirect draw or copy may read a compute write as.</summary>
    public const AccessFlags ConsumerReads = AccessFlags.VertexAttributeReadBit | AccessFlags.IndirectCommandReadBit
        | AccessFlags.ShaderReadBit | AccessFlags.UniformReadBit | AccessFlags.TransferReadBit;

    public static void Memory(IVulkanContext ctx, CommandBuffer cb, PipelineStageFlags src, AccessFlags srcAccess,
        PipelineStageFlags dst, AccessFlags dstAccess)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>One image from <paramref name="from"/> to <paramref name="to"/>, its contents kept (unless <paramref name="from"/> is undefined).</summary>
    public static void Layout(IVulkanContext ctx, CommandBuffer cb, GpuImage image, ImageLayout from, ImageLayout to,
        PipelineStageFlags src, AccessFlags srcAccess, PipelineStageFlags dst, AccessFlags dstAccess)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image.Handle,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, image.MipLevels, 0, image.ArrayLayers),
        };
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 0, null, 0, null, 1, &barrier);
    }

    /// <summary>An execution-only barrier (write-after-read).</summary>
    public static void Execution(IVulkanContext ctx, CommandBuffer cb, PipelineStageFlags src, PipelineStageFlags dst) =>
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 0, null, 0, null, 0, null);

    /// <summary>
    /// Before a stage's first pass: earlier commands (last frame's draws and copies, this frame's uploads and earlier
    /// stages) are done with what the passes read and write, and their writes are visible.
    /// </summary>
    public static void BeforeCompute(IVulkanContext ctx, CommandBuffer cb) =>
        Memory(ctx, cb, PipelineStageFlags.AllCommandsBit, AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

    /// <summary>Between two passes where the later one reads or writes what the earlier one wrote.</summary>
    public static void ComputeToCompute(IVulkanContext ctx, CommandBuffer cb) =>
        Memory(ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

    /// <summary>After a stage's last writing pass: its writes are visible to every later reader.</summary>
    public static void AfterCompute(IVulkanContext ctx, CommandBuffer cb) =>
        Memory(ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.AllCommandsBit, ConsumerReads);
}
