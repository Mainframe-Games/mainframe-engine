namespace MainframeEngine;

/// <summary>Creation settings for <see cref="VulkanRenderer"/>, filled from <see cref="EngineOptions"/>.</summary>
internal readonly record struct VulkanRendererOptions
{
    public bool EnableValidation { get; init; }
    public bool VSync { get; init; }

    /// <summary>Adds transfer-source usage to the swapchain so frames can be read back.</summary>
    public bool EnableFrameCapture { get; init; }

    /// <summary>The initial <see cref="IVulkanContext.AntiAliasing"/>.</summary>
    public AntiAliasing AntiAliasing { get; init; }

    /// <summary>The initial <see cref="IVulkanContext.TaaSharpness"/>.</summary>
    public float TaaSharpness { get; init; }

    /// <summary>The initial <see cref="IVulkanContext.TaaSupersampledHistory"/>.</summary>
    public bool TaaSupersampledHistory { get; init; }

    /// <summary>Per-pass GPU breadcrumbs (<see cref="EngineOptions.GpuBreadcrumbs"/>).</summary>
    public bool GpuBreadcrumbs { get; init; }

    /// <summary>Tests: throw <see cref="VulkanDeviceLostException"/> after submitting this frame (0: never).</summary>
    public ulong SimulateDeviceLostAtFrame { get; init; }

    /// <summary>What runs <see cref="Scaling3DMode.Dlss"/> (<see cref="EngineOptions.Upscaler"/>).</summary>
    public TemporalUpscaler? Upscaler { get; init; }

    /// <summary>Why <see cref="Upscaler"/> is null, for the log.</summary>
    public string? NoUpscalerReason { get; init; }

    /// <summary>GPU zone settings (<see cref="ProfilerOptions.GpuTimings"/>, zones per frame); null uses <see cref="Profiler.Options"/>.</summary>
    public ProfilerOptions? Profiler { get; init; }
}
