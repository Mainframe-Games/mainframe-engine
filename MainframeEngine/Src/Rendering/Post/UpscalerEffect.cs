using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Runs the renderer's <see cref="TemporalUpscaler"/> in TAA's place (<see cref="Scaling3DMode.Dlss"/>), with the same needs:
/// the prepass's motion vectors and the projection jitter. It puts the scene's images in the state that
/// <see cref="UpscalerFrame"/> promises and makes the output readable for the effects after it. On a frame that cannot be
/// upscaled so (no camera, no motion vectors, or the upscaler declined) <see cref="SpatialUpscaleEffect"/> fills the output.
/// The renderer owns the upscaler. Allocates nothing per frame.
/// </summary>
internal sealed unsafe class UpscalerEffect(VulkanRenderer renderer) : PostEffect("upscaler", PostStage.BeforeTonemap, PostEffectOrder.Taa)
{
    // DLSS writes the output in compute shaders, after clearing it with a transfer.
    private const PipelineStageFlags OutputStages = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit;
    private const AccessFlags OutputAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit;

    private ulong _lastFrame; // the last frame upscaled; 0 after a resize

    /// <summary>Frames upscaled (tests).</summary>
    internal long Frames { get; private set; }

    /// <summary>Frames that asked for a new history (tests).</summary>
    internal long ResetFrames { get; private set; }

    public override PostEffectNeeds Needs => PostEffectNeeds.Velocity | PostEffectNeeds.Jitter;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.Scaling3DMode == Scaling3DMode.Dlss;

    protected override void OnResize(PostEffectContext context)
    {
        _lastFrame = 0;
        renderer.Upscaler?.Resize();
    }

    protected override void OnRecord(PostEffectContext context)
    {
        context.RecordTranslucentDepthAndVelocity(); // #293: as for TAA
        var scene = context.Scene;
        if (!scene.HasPrepass || !context.HasCamera || renderer.Upscaler is not { } upscaler || renderer.UpscalerOutput is not { } output)
            return;

        var cb = context.CommandBuffer;
        var reset = !context.Camera.HistoryValid || _lastFrame == 0 || _lastFrame + 1 != context.FrameNumber;
        BeforeUpscale(cb, output);
        var done = upscaler.Record(new UpscalerFrame
        {
            Commands = cb,
            Color = renderer.SceneTarget.GetColor(0),
            Depth = renderer.SceneTarget.Depth!,
            Motion = renderer.VelocityImage,
            Output = output,
            RenderExtent = scene.RenderExtent,
            OutputExtent = scene.OutputExtent,
            JitterPixels = JitterPixels(context.Camera.Jitter, scene.RenderExtent),
            Reset = reset,
            DeltaTime = context.DeltaTime,
            FrameNumber = context.FrameNumber,
        });
        AfterUpscale(cb, output);
        if (!done)
            return;
        renderer.MarkOutputColorWritten();
        _lastFrame = context.FrameNumber;
        Frames++;
        if (reset)
            ResetFrames++;
    }

    /// <summary>A jitter in NDC (+Y up) as render pixels, x right and y down (<see cref="TaaParams.JitterPixels"/>).</summary>
    internal static Vector2 JitterPixels(Vector2 ndc, Extent2D render) => new(ndc.X * render.Width * 0.5f, -ndc.Y * render.Height * 0.5f);

    // The scene's passes made their images readable by fragment shaders only. The output is written whole, so what it held may go.
    private void BeforeUpscale(CommandBuffer cb, GpuImage output)
    {
        var memory = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
        };
        var image = OutputBarrier(output, ImageLayout.Undefined, ImageLayout.General,
            AccessFlags.ColorAttachmentWriteBit, OutputAccess);
        renderer.Vk.CmdPipelineBarrier(cb,
            PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit |
            PipelineStageFlags.FragmentShaderBit, // last frame's reads of the output
            OutputStages, 0, 1, &memory, 0, null, 1, &image);
    }

    private void AfterUpscale(CommandBuffer cb, GpuImage output)
    {
        var image = OutputBarrier(output, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, OutputAccess, AccessFlags.ShaderReadBit);
        renderer.Vk.CmdPipelineBarrier(cb, OutputStages, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, 0, 0, null, 0, null, 1, &image);
    }

    private static ImageMemoryBarrier OutputBarrier(GpuImage output, ImageLayout from, ImageLayout to, AccessFlags source, AccessFlags destination) => new()
    {
        SType = StructureType.ImageMemoryBarrier,
        SrcAccessMask = source,
        DstAccessMask = destination,
        OldLayout = from,
        NewLayout = to,
        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
        Image = output.Handle,
        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
    };
}
