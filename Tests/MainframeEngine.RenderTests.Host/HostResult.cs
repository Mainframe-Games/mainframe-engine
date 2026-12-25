using System.Text.Json;

namespace MainframeEngine.RenderTests.Host;

/// <summary>What one host run reports back to the test (written as <c>result.json</c>).</summary>
public sealed record HostResult
{
    public const string FileName = "result.json";

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public required string Scene { get; init; }
    public required string DeviceName { get; init; }
    public required string Driver { get; init; }

    /// <summary>
    /// <c>VkPhysicalDeviceType</c> as Silk.NET names it: <c>DiscreteGpu</c>, <c>IntegratedGpu</c>, <c>VirtualGpu</c>,
    /// <c>Cpu</c> (a software rasterizer such as lavapipe) or <c>Other</c>.
    /// </summary>
    public string DeviceType { get; init; } = "";

    /// <summary>True on a CPU (software) Vulkan device: wall-clock frame rates say nothing about the engine there.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCpuDevice => DeviceType == nameof(Silk.NET.Vulkan.PhysicalDeviceType.Cpu);

    /// <summary>Golden-image folder for this driver: <c>lavapipe</c>, <c>moltenvk</c>, ...</summary>
    public required string PlatformTag { get; init; }

    public required bool ValidationEnabled { get; init; }
    public required int ValidationWarnings { get; init; }
    public required int ValidationErrors { get; init; }
    public required IReadOnlyList<string> ValidationMessages { get; init; }
    public required int RenderedFrames { get; init; }

    /// <summary>The fixed content scale the host ran at (<c>--scale</c>): captures are the window size × this in pixels.</summary>
    public float ContentScale { get; init; } = 1f;

    /// <summary>What <c>Engine.Run()</c> returned (the host process exits with it).</summary>
    public int ExitCode { get; init; }

    /// <summary>Scene-specific self-checks that failed (empty when all passed).</summary>
    public IReadOnlyList<string> SceneCheckFailures { get; init; } = [];

    /// <summary>Managed bytes allocated on the main thread over <see cref="MeasuredFrames"/>; null when not measured.</summary>
    public long? AllocatedBytes { get; init; }
    public int MeasuredFrames { get; init; }

    /// <summary>The first frames of the measured window that allocated: "frame N: B bytes in T ms" (at most 8).</summary>
    public IReadOnlyList<string> AllocatingFrames { get; init; } = [];

    public required IReadOnlyList<CaptureInfo> Captures { get; init; }

    /// <summary>Pipeline-cache bytes the renderer accepted from disk at startup (0 = cold cache).</summary>
    public int PipelineCacheLoadedBytes { get; init; }

    /// <summary>Whether the pipeline cache loaded its file on a background thread (MoltenVK, ADR 0176).</summary>
    public bool PipelineCacheLoadsInBackground { get; init; }

    /// <summary>GPU allocator totals at the end of the run (before teardown).</summary>
    public int GpuDeviceMemoryCount { get; init; }
    public int GpuAllocationCount { get; init; }
    public long GpuReservedBytes { get; init; }
    public int ShaderModuleCount { get; init; }

    /// <summary>The device's <c>maxMemoryAllocationCount</c> limit.</summary>
    public long MaxMemoryAllocationCount { get; init; }

    /// <summary>Frame times over the <c>--perf</c> window (wall clock between frames, VSync off), in ms; 0 when not measured.</summary>
    public double AverageFrameMs { get; init; }
    public double P95FrameMs { get; init; }
    public int PerfMeasuredFrames { get; init; }

    /// <summary>
    /// CPU time per frame over the same window (<c>Engine.LastFrameCpuMilliseconds</c>: update, draw lists and
    /// command recording, without GPU/swapchain waits), in ms; 0 when not measured.
    /// </summary>
    public double AverageCpuFrameMs { get; init; }
    public double P95CpuFrameMs { get; init; }

    /// <summary>Frames recorded beside the next update (<c>RENDER_PIPELINED=1</c>).</summary>
    public long OverlappedFrames { get; init; }

    /// <summary>Of those, the ones whose update waited for the recording before its end.</summary>
    public long EarlyJoins { get; init; }

    /// <summary>The state hash of the world as the scene ends.</summary>
    public ulong WorldHash { get; init; }

    /// <summary>The configuration the engine was built in (Debug/Release).</summary>
    public string Configuration { get; init; } = "";

    /// <summary>Mesh draw statistics of the last frame (instances, culled, draw calls).</summary>
    public int MeshInstances { get; init; }
    public int MeshGpuInstances { get; init; }
    public int MeshDrawCalls { get; init; }
    public int MeshShadowDrawCalls { get; init; }

    /// <summary>Average CPU / GPU time of the shadow pass over the perf frames (ShadowSystem timings), in ms.</summary>
    public double ShadowCpuMs { get; init; }

    public double ShadowGpuMs { get; init; }
    public int MeshPipelines { get; init; }

    /// <summary>G10 (<c>--profile</c>): average GPU ms per zone over the profiled frames (logged, not gated: machine-dependent).</summary>
    public Dictionary<string, double> GpuZones { get; init; } = [];

    /// <summary>G10: the top CPU scopes by self ms per frame over the profiled frames.</summary>
    public Dictionary<string, double> TopCpuScopes { get; init; } = [];

    /// <summary>G10: the GPU zone names of the last profiled frame, in begin order.</summary>
    public List<string> GpuZoneOrder { get; init; } = [];

    /// <summary>G10: frames between the newest recorded frame and the newest with GPU zones (min, max over the window).</summary>
    public int GpuReadbackLatencyMin { get; init; }

    public int GpuReadbackLatencyMax { get; init; }

    /// <summary>G10: GPU zones with a negative duration, or outside their frame's GPU span (must be 0).</summary>
    public int GpuZoneErrors { get; init; }

    /// <summary>G10: frames whose GPU zones arrived (with --profile).</summary>
    public int ProfiledFrames { get; init; }

    /// <summary>G10: the GPU profiler's capabilities on this device.</summary>
    public bool GpuTimestampsSupported { get; init; }

    public bool GpuSamplesAtEncoderBoundaries { get; init; }

    public bool GpuDebugLabels { get; init; }

    /// <summary>G10 (<c>gamehost --stream</c>): profile frames the in-process editor-link server received.</summary>
    public int StreamedFrames { get; init; }

    /// <summary>G10: <c>Profiler.UnbalancedScopes</c> and <c>DroppedEvents</c> at the end (must be 0).</summary>
    public long ProfilerUnbalancedScopes { get; init; }

    public long ProfilerDroppedEvents { get; init; }

    public sealed record CaptureInfo(uint Frame, string Path, int Width, int Height);
}
