using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>A <see cref="DepthPyramid"/> as <c>SceneCull</c> reads it (the <c>occlusion…</c> fields of <c>CullView</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuOcclusionView
{
    public Matrix4x4 ViewProjection;
    public Vector3 Origin;
    public uint Levels; // 0: nothing is tested
    public DepthPyramidStarts Starts;
    public int Width, Height;
    public uint Pad0, Pad1;
}

/// <summary>Where each level of a <see cref="DepthPyramid"/> starts in its buffer.</summary>
[System.Runtime.CompilerServices.InlineArray(DepthPyramid.Levels)]
internal struct DepthPyramidStarts
{
    private uint _first;
}

/// <summary>
/// The farthest depths of the main view's last depth prepass, in levels of ever larger texels (#444, docs/rendering/gpu-scene.md#occlusion). The
/// next frame's <see cref="GpuCull"/> leaves out what lies behind them from where that camera stood. A buffer and not an image, because
/// the kernels that cull bind buffers only.
/// </summary>
/// <param name="ctx">The renderer.</param>
/// <remarks>Render thread only. Allocation-free once its buffer fits the view.</remarks>
internal sealed unsafe class DepthPyramid(IVulkanContext ctx) : IDisposable
{
    /// <summary>Levels: the texels of the last are 512 pixels wide, and a box may cover three of them.</summary>
    public const int Levels = 8;

    /// <summary>
    /// How far the camera may move between two frames, in metres. What it sees from the new place may have been hidden from the old one: a
    /// moment later it is seen, which is one frame late. After a jump that would be a frame of missing things.
    /// </summary>
    public const float LargestStep = 2f;

    private const int LevelsPerPass = 4; // DepthPyramid.vk.comp's kLevels
    private const int GroupSize = 8;
    private const int Slots = IVulkanContext.MaxFramesInFlight;

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public fixed uint Starts[LevelsPerPass];
        public uint Width, Height;
        public uint Start;
        public uint Block;
    }

    private readonly ComputeShader _shader = new("Shaders/Mesh/DepthPyramid.vk.comp.spv",
        new ComputeShaderLayout([new ComputeBufferSlot("pyramid", 0, ReadOnly: false)], sizeof(Push), GroupSize, GroupSize, 1), "DepthPyramid")
    { ReadsImage = true };

    private readonly DescriptorSet[] _sets = new DescriptorSet[Slots];
    private DescriptorPool _pool;
    private GpuOcclusionView _view;
    private Vector3 _camera;
    private ulong _frame; // it was drawn in, 0: never
    private bool _disposed;

    /// <summary>The levels, one after the other.</summary>
    public GpuBuffer? Buffer { get; private set; }

    /// <summary>Forgets what was drawn: the next frame tests nothing (a camera cut).</summary>
    public void Reset() => _frame = 0;

    /// <summary>What the frame that is being recorded can test against, seen from <paramref name="camera"/>; without levels when last frame's view does not say what that sees.</summary>
    public GpuOcclusionView ViewFrom(Vector3 camera) =>
        _frame != 0 && _frame + 1 == ctx.FrameNumber && Vector3.DistanceSquared(camera, _camera) <= LargestStep * LargestStep ? _view : default;

    /// <summary>Records the building, after the depth prepass and with no render pass active. The depth stays readable.</summary>
    /// <param name="cb">The frame's command buffer.</param>
    /// <param name="depth">The prepass's depth.</param>
    /// <param name="extent">Its size.</param>
    /// <param name="viewProjection">What it was drawn with, without the jitter, for positions relative to <paramref name="origin"/>.</param>
    /// <param name="origin">The render origin.</param>
    /// <param name="camera">Where the camera is in the world.</param>
    public void Record(CommandBuffer cb, GpuImage depth, Extent2D extent, in Matrix4x4 viewProjection, Vector3 origin, Vector3 camera)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kernel = _shader.Kernel(ctx);
        if (_pool.Handle == 0)
        {
            _pool = kernel.CreatePool(Slots);
            for (var i = 0; i < Slots; i++)
                _sets[i] = kernel.AllocateSet(_pool);
        }

        _view = new GpuOcclusionView { ViewProjection = viewProjection, Origin = origin, Levels = Levels, Width = (int)extent.Width, Height = (int)extent.Height };
        _camera = camera;
        _frame = ctx.FrameNumber;
        var texels = PlaceLevels(extent, ref _view.Starts);
        if (Buffer is null || Buffer.Size != texels * sizeof(float))
        {
            Buffer?.Dispose(); // held until the frames that use it are done
            Buffer = GpuBuffer.Create(ctx, texels * sizeof(float), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit, GpuMemoryUsage.DeviceLocal);
        }

        var set = _sets[ctx.FrameSlot]; // no frame in flight reads it
        kernel.WriteSet(set, [Buffer.Handle]);
        kernel.WriteImage(set, depth.View, ImageLayout.DepthStencilReadOnlyOptimal);

        DepthBarrier(cb, depth, PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit, AccessFlags.DepthStencilAttachmentWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit);
        ComputeBarriers.Execution(ctx, cb, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit); // this frame's culling has read the last one
        kernel.Bind(cb);
        kernel.BindSet(cb, set);
        var (width, height, block) = (extent.Width, extent.Height, 4u);
        for (var level = 0; level < Levels; level += LevelsPerPass)
        {
            var push = new Push { Width = width, Height = height, Block = block, Start = level == 0 ? 0 : _view.Starts[level - 1] };
            for (var i = 0; i < LevelsPerPass; i++)
                push.Starts[i] = _view.Starts[level + i];
            if (level != 0)
                ComputeBarriers.ComputeToCompute(ctx, cb);
            kernel.Push(cb, push);
            (width, height, block) = (Up(width, block), Up(height, block), 2);
            ctx.Vk.CmdDispatch(cb, Up(width, GroupSize), Up(height, GroupSize), 1);
            (width, height) = (Up(width, 1 << LevelsPerPass - 1), Up(height, 1 << LevelsPerPass - 1));
        }

        // The scene pass attaches the depth again, in another layout.
        DepthBarrier(cb, depth, PipelineStageFlags.ComputeShaderBit, 0, PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit);
    }

    /// <summary>Places the levels for a view of <paramref name="extent"/> one after the other, and returns how many texels they have.</summary>
    internal static uint PlaceLevels(Extent2D extent, ref DepthPyramidStarts starts)
    {
        var next = 0u;
        for (var level = 0; level < Levels; level++)
        {
            starts[level] = next;
            next += Up(extent.Width, 4u << level) * Up(extent.Height, 4u << level);
        }

        return next;
    }

    private static uint Up(uint size, uint by) => (size + by - 1) / by;

    private void DepthBarrier(CommandBuffer cb, GpuImage depth, PipelineStageFlags src, AccessFlags srcAccess, PipelineStageFlags dst, AccessFlags dstAccess)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            NewLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = depth.Handle,
            SubresourceRange = new ImageSubresourceRange(VkHelpers.DepthBarrierAspects(depth.Format), 0, 1, 0, 1),
        };
        ctx.Vk.CmdPipelineBarrier(cb, src, dst, 0, 0, null, 0, null, 1, &barrier);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_pool.Handle != 0)
            _shader.Kernel(ctx).ReleasePool(_pool);
        _shader.Dispose();
        Buffer?.Dispose();
    }
}
