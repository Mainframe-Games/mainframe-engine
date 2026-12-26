using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Something other than the engine's own TAAU that brings the main view from its render size to the window's, from this
/// frame and the ones before it (<see cref="Scaling3DMode.Dlss"/>; docs/rendering/post-processing.md#dlss). The renderer owns
/// it: it asks for extensions before the instance and the device are made, starts it when the mode is first chosen, and
/// disposes it with the device idle. When any of that fails the renderer says why once and uses TAAU.
/// </summary>
internal abstract class TemporalUpscaler : IDisposable
{
    /// <summary>For the log.</summary>
    public abstract string Name { get; }

    /// <summary>The instance extensions it needs. One that the loader lacks turns the upscaler off.</summary>
    public virtual void AddInstanceExtensions(ICollection<string> extensions) { }

    /// <summary>
    /// The device extensions it needs. One that the device lacks turns the upscaler off, and so does a device without
    /// <c>bufferDeviceAddress</c> or <c>shaderStorageImageWriteWithoutFormat</c>, which are enabled for it.
    /// </summary>
    public virtual void AddDeviceExtensions(ICollection<string> extensions) { }

    /// <summary>Before the device is made, and before <see cref="AddDeviceExtensions"/>: whether this graphics card can run it.</summary>
    public virtual bool IsSupported(Instance instance, PhysicalDevice device, out string? reason)
    {
        reason = null;
        return true;
    }

    /// <summary>When the mode is first chosen, the device made. False, with a reason for the log, when it cannot run here.</summary>
    public abstract bool TryInitialize(IVulkanContext context, out string? reason);

    /// <summary>The render or the output size changed (the device is idle): release what depends on them.</summary>
    public virtual void Resize() { }

    /// <summary>
    /// Records the upscale into <see cref="UpscalerFrame.Commands"/>, with no render pass active. It may leave its own
    /// pipeline and descriptor sets bound. False when it wrote nothing: the frame is then upscaled bilinearly. Allocates nothing.
    /// </summary>
    public abstract bool Record(in UpscalerFrame frame);

    public abstract void Dispose();
}

/// <summary>
/// One frame for a <see cref="TemporalUpscaler"/>. The images are readable by compute shaders in the layouts named here, and
/// the upscaler leaves them in those layouts.
/// </summary>
internal readonly struct UpscalerFrame
{
    public required CommandBuffer Commands { get; init; }

    /// <summary>Linear HDR at the render size, <c>SHADER_READ_ONLY_OPTIMAL</c>.</summary>
    public required GpuImage Color { get; init; }

    /// <summary>Reversed depth (near = 1) at the render size, <c>DEPTH_STENCIL_READ_ONLY_OPTIMAL</c>.</summary>
    public required GpuImage Depth { get; init; }

    /// <summary>
    /// Motion at the render size, <c>SHADER_READ_ONLY_OPTIMAL</c>: this frame's UV minus last frame's, both without jitter.
    /// Times <see cref="MotionScale"/> it is in render pixels and points to where the pixel was.
    /// </summary>
    public required GpuImage Motion { get; init; }

    /// <summary>Linear HDR at the output size, to be written as a storage image or cleared, <c>GENERAL</c>. Its old content is gone.</summary>
    public required GpuImage Output { get; init; }

    public required Extent2D RenderExtent { get; init; }

    public required Extent2D OutputExtent { get; init; }

    /// <summary>How far the jitter moved the geometry this frame, in render pixels: x right, y down.</summary>
    public required Vector2 JitterPixels { get; init; }

    /// <summary>True when what was accumulated has nothing to do with this frame: the first one, a camera cut, a resize.</summary>
    public required bool Reset { get; init; }

    public required float DeltaTime { get; init; }

    public required ulong FrameNumber { get; init; }

    /// <summary>What <see cref="Motion"/> is multiplied with to point back in render pixels.</summary>
    public Vector2 MotionScale => new(-(float)RenderExtent.Width, -(float)RenderExtent.Height);
}
