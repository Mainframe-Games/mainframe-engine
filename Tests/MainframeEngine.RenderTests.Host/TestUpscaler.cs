using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host;

/// <summary>What <see cref="TestUpscaler"/> does (<c>--upscaler</c>).</summary>
public enum TestUpscalerKind
{
    Works,

    /// <summary>Works, reading the jitter with the wrong sign: a worse picture proves that the sign matters.</summary>
    WrongJitter,

    /// <summary>Works, reading the motion with the wrong sign.</summary>
    WrongMotion,

    NoInstanceExtension,
    NoDeviceExtension,
    DoesNotStart,

    /// <summary>Starts, then writes no frame.</summary>
    Declines,

    /// <summary>DLSS itself, where it is installed (docs/rendering/post-processing.md#dlss).</summary>
    Dlss,
}

/// <summary>Whether this machine has DLSS's files (<c>mfe add dlss</c>).</summary>
public static class DlssMachine
{
    public static bool IsInstalled => DlssFiles.Find() is not null;
}

/// <summary>
/// A temporal upscaler in DLSS's place (<c>Assets/Shaders/test_upscaler.slang</c>), for machines without an NVIDIA card. It
/// throws when a frame is not what <see cref="UpscalerFrame"/> promises; validation sees the layouts.
/// </summary>
internal sealed unsafe class TestUpscaler(TestUpscalerKind kind) : TemporalUpscaler
{
    private static readonly nint EntryPoint = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");

    private IVulkanContext _ctx = null!;
    private DescriptorSetLayout _setLayout;
    private DescriptorPool _pool;
    private readonly DescriptorSet[] _sets = new DescriptorSet[2];
    private PipelineLayout _layout;
    private Pipeline _pipeline;
    private Sampler _sampler;
    private readonly GpuImage?[] _history = new GpuImage?[2];
    private int _write;

    public override string Name => "The test upscaler";

    public override void AddInstanceExtensions(ICollection<string> extensions)
    {
        extensions.Add("VK_KHR_surface"); // one that the engine asks for already
        if (kind == TestUpscalerKind.NoInstanceExtension)
            extensions.Add("VK_TEST_not_there");
    }

    public override void AddDeviceExtensions(ICollection<string> extensions)
    {
        extensions.Add("VK_KHR_swapchain");
        if (kind == TestUpscalerKind.NoDeviceExtension)
            extensions.Add("VK_TEST_not_there");
    }

    public override bool TryInitialize(IVulkanContext context, out string? reason)
    {
        reason = kind == TestUpscalerKind.DoesNotStart ? "it was told not to" : null;
        if (reason is not null)
            return false;
        _ctx = context;
        var images = new DescriptorSetLayoutBinding { DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
        var storage = images with { DescriptorType = DescriptorType.StorageImage };
        _setLayout = PipelineBuilder.CreateSetLayout(context,
        [
            images with { Binding = 0 }, images with { Binding = 1 }, images with { Binding = 2 }, images with { Binding = 3 },
            images with { Binding = 4, DescriptorType = DescriptorType.Sampler }, storage with { Binding = 5 }, storage with { Binding = 6 },
        ], Name);
        _pool = PipelineBuilder.CreatePool(context, 2,
        [
            new() { Type = DescriptorType.SampledImage, DescriptorCount = 8 },
            new() { Type = DescriptorType.Sampler, DescriptorCount = 2 },
            new() { Type = DescriptorType.StorageImage, DescriptorCount = 4 },
        ], Name);
        for (var i = 0; i < 2; i++)
            _sets[i] = PipelineBuilder.AllocateSet(context, _pool, _setLayout, Name);
        _sampler = GpuTexture.CreateSampler(context, TextureSampling.LinearClamp, 1);
        _layout = PipelineBuilder.CreateLayout(context, [_setLayout], (uint)sizeof(Push), ShaderStageFlags.ComputeBit, Name);
        var info = new ComputePipelineCreateInfo
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = context.Shaders.Get("Shaders/test_upscaler.spv"),
                PName = (byte*)EntryPoint,
            },
            Layout = _layout,
        };
        context.Vk.CreateComputePipelines(context.Device, default, 1, in info, null, out _pipeline).Check("vkCreateComputePipelines (test upscaler)");
        return true;
    }

    public override void Resize()
    {
        for (var i = 0; i < 2; i++)
        {
            _history[i]?.Dispose();
            _history[i] = null;
        }
    }

    public override bool Record(in UpscalerFrame frame)
    {
        if (kind == TestUpscalerKind.Declines)
            return false;
        Require(frame.Color, frame.RenderExtent, SceneTextures.ColorFormat);
        Require(frame.Motion, frame.RenderExtent, SceneTextures.VelocityFormat);
        Require(frame.Depth, frame.RenderExtent, frame.Depth.Format);
        Require(frame.Output, frame.OutputExtent, SceneTextures.ColorFormat);
        if (MathF.Abs(frame.JitterPixels.X) > 0.5f || MathF.Abs(frame.JitterPixels.Y) > 0.5f)
            throw new InvalidOperationException($"A jitter of {frame.JitterPixels} render pixels.");
        if (_history[0] is null)
        {
            if (!frame.Reset)
                throw new InvalidOperationException("The first frame of this size does not ask for a reset.");
            CreateHistory(frame);
        }

        var vk = _ctx.Vk;
        var cb = frame.Commands;
        _write = 1 - _write;
        // Last frame's history and output are written; the images stay in GENERAL.
        var memory = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
        };
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &memory, 0, null, 0, null);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Compute, _pipeline);
        var set = _sets[_write];
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Compute, _layout, 0, 1, &set, 0, null);
        var push = new Push
        {
            RenderSize = new Vector2(frame.RenderExtent.Width, frame.RenderExtent.Height),
            OutputSize = new Vector2(frame.OutputExtent.Width, frame.OutputExtent.Height),
            JitterPixels = kind == TestUpscalerKind.WrongJitter ? -frame.JitterPixels : frame.JitterPixels,
            MotionScale = kind == TestUpscalerKind.WrongMotion ? -frame.MotionScale : frame.MotionScale,
            Reset = frame.Reset ? 1u : 0u,
        };
        vk.CmdPushConstants(cb, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &push);
        vk.CmdDispatch(cb, (frame.OutputExtent.Width + 7) / 8, (frame.OutputExtent.Height + 7) / 8, 1);
        return true;
    }

    private static void Require(GpuImage image, Extent2D extent, Format format)
    {
        if (image.Width != extent.Width || image.Height != extent.Height || image.Format != format)
            throw new InvalidOperationException($"An image of {image.Width}x{image.Height} {image.Format}, expected {extent.Width}x{extent.Height} {format}.");
    }

    // The device was idle when the old images went (Resize), so no frame in flight has these sets bound.
    private void CreateHistory(in UpscalerFrame frame)
    {
        var barriers = stackalloc ImageMemoryBarrier[2];
        for (var i = 0; i < 2; i++)
        {
            _history[i] = GpuImage.Create(_ctx, new GpuImageDesc(frame.OutputExtent.Width, frame.OutputExtent.Height, SceneTextures.ColorFormat,
                ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit));
            barriers[i] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                OldLayout = ImageLayout.Undefined,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _history[i]!.Handle,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            };
        }

        _ctx.Vk.CmdPipelineBarrier(frame.Commands, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.ComputeShaderBit, 0, 0, null, 0, null, 2, barriers);
        for (var i = 0; i < 2; i++)
        {
            Write(i, 0, DescriptorType.SampledImage, frame.Color.View, ImageLayout.ShaderReadOnlyOptimal);
            Write(i, 1, DescriptorType.SampledImage, frame.Depth.View, ImageLayout.DepthStencilReadOnlyOptimal);
            Write(i, 2, DescriptorType.SampledImage, frame.Motion.View, ImageLayout.ShaderReadOnlyOptimal);
            Write(i, 3, DescriptorType.SampledImage, _history[1 - i]!.View, ImageLayout.General);
            Write(i, 4, DescriptorType.Sampler, default, ImageLayout.Undefined);
            Write(i, 5, DescriptorType.StorageImage, frame.Output.View, ImageLayout.General);
            Write(i, 6, DescriptorType.StorageImage, _history[i]!.View, ImageLayout.General);
        }
    }

    private void Write(int set, uint binding, DescriptorType type, ImageView view, ImageLayout layout)
    {
        var info = new DescriptorImageInfo { Sampler = _sampler, ImageView = view, ImageLayout = layout };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _sets[set],
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = type,
            PImageInfo = &info,
        };
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
    }

    public override void Dispose()
    {
        if (_ctx is null)
            return; // it never started
        Resize();
        var vk = _ctx.Vk;
        vk.DestroyPipeline(_ctx.Device, _pipeline, null);
        vk.DestroyPipelineLayout(_ctx.Device, _layout, null);
        vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
        vk.DestroyDescriptorSetLayout(_ctx.Device, _setLayout, null);
        vk.DestroySampler(_ctx.Device, _sampler, null);
    }

    // As declared in test_upscaler.slang.
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public Vector2 RenderSize, OutputSize, JitterPixels, MotionScale;
        public uint Reset;
    }
}
