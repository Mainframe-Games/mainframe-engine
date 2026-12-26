using System.Globalization;

namespace MainframeEngine.RenderTests.Host;

/// <summary>
/// Command line: <c>&lt;scene&gt; --out &lt;dir&gt; [--capture 30,60] [--frames N] [--alloc warmup:count]
/// [--size WxH] [--scale S] [--hidden] [--resize WxH@frame] [--toggle-vsync frame] [--quit-error frame] [--minimize frame]
/// [--render-on-demand frame] [--input frame]
/// [--pipeline-cache dir] [--count N] [--perf warmup:frames] [--perf-on-cpu warmup:frames] [--no-validation] [--ui-hidden-until frame] [--update-rate hz] [--no-shadows]
/// [--prepass] [--jitter] [--velocity-view] [--aa none|fxaa|taa] [--taa-sharpness S] [--taa-supersampled]</c>.
/// </summary>
public sealed record HostOptions
{
    public required string Scene { get; init; }
    public required string OutputDirectory { get; init; }
    public uint[] CaptureFrames { get; init; } = [];
    public int MaxFrames { get; init; }
    public int AllocationWarmupFrames { get; init; }
    public int AllocationMeasuredFrames { get; init; }

    /// <summary>
    /// The most frames an allocation gate measures on a CPU device (lavapipe, CI). There the frames, rasterised on the
    /// CPU, were 58% of the suite's frames (2026-12); the gate measures managed allocations, which do not depend on the
    /// device, so a GPU device (the local <c>just test-render</c>) keeps measuring each test's whole window. The warm-up
    /// is never shortened: one-off allocations stay outside the window.
    /// </summary>
    public const int CpuAllocationMeasuredFrames = 60;

    /// <summary>The frames an allocation gate asking for <paramref name="requested"/> measures on a device of this type.</summary>
    public static int AllocationMeasuredFramesOn(string deviceType, int requested)
        => deviceType == nameof(Silk.NET.Vulkan.PhysicalDeviceType.Cpu) ? Math.Min(requested, CpuAllocationMeasuredFrames) : requested;
    /// <summary>Window size in layout points; the capture is <see cref="Width"/> × <see cref="Scale"/> pixels wide.</summary>
    public int Width { get; init; } = 320;
    public int Height { get; init; } = 240;

    /// <summary>
    /// Fixed content scale (<c>EngineOptions.ContentScale</c>): captures are exactly <see cref="Width"/>×<see cref="Height"/>
    /// × this many pixels and the UI's dp ratio is this, whatever the display's backing scale. Defaults to
    /// <see cref="CanonicalScale"/>.
    /// </summary>
    public float Scale { get; init; } = CanonicalScale;

    /// <summary>
    /// The scale the goldens are recorded at: 2 on macOS (the <c>moltenvk</c> set, first recorded on a Retina display),
    /// 1 elsewhere (<c>lavapipe</c> and other drivers).
    /// </summary>
    public static float CanonicalScale => OperatingSystem.IsMacOS() ? 2f : 1f;
    public bool Hidden { get; init; }

    /// <summary>Resize the window to <see cref="ResizeTo"/> (layout points, × <see cref="Scale"/> pixels) on this frame; 0 = never.</summary>
    public uint ResizeAtFrame { get; init; }
    public (int Width, int Height) ResizeTo { get; init; }

    /// <summary>Flip <c>Renderer.VSync</c> (present mode → swapchain recreation) on this frame; 0 = never.</summary>
    public uint ToggleVSyncAtFrame { get; init; }

    /// <summary>Call <c>Quit(ExitCode.Error)</c> on this frame; 0 = never.</summary>
    public uint QuitWithErrorAtFrame { get; init; }

    /// <summary>G15: the renderer reports the device lost after submitting this frame (<c>--simulate-device-lost</c>); 0 = never.</summary>
    public ulong SimulateDeviceLostAtFrame { get; init; }

    /// <summary>
    /// Minimise the window on this frame and restore it about 1.5 s later (the engine must block on events, not spin,
    /// and resume rendering after the restore); 0 = never.
    /// </summary>
    public uint MinimizeAtFrame { get; init; }

    /// <summary>
    /// Switch render on demand on at this frame, then a worker idles 1 s (no frame may render) and requests five frames
    /// (each must render within 100 ms), then switches it off; 0 = never.
    /// </summary>
    public uint RenderOnDemandAtFrame { get; init; }

    /// <summary>
    /// First frame of a scripted right-button drag (synthetic SDL mouse events: button down, motion, button up over
    /// <see cref="RenderTestGame.InputFrames"/> frames), which the <c>mouse-look</c> scene turns into camera rotation; 0 = never.
    /// </summary>
    public uint InputAtFrame { get; init; }

    /// <summary>Directory for the persisted pipeline cache (overrides <c>MAINFRAME_PIPELINE_CACHE_DIR</c>).</summary>
    public string? PipelineCacheDirectory { get; init; }

    /// <summary>Scene-specific size (the instance count of the <c>instances</c> scene); 0 = the scene's default.</summary>
    public int Count { get; init; }

    /// <summary>Frame-time measurement: frames skipped first, then frames measured; 0 = off.</summary>
    public int PerfWarmupFrames { get; init; }
    public int PerfMeasuredFrames { get; init; }

    /// <summary>
    /// The <c>--perf</c> window on a CPU device (lavapipe), for tests that only report its timings there: the host measures
    /// this many frames instead and quits after them. 0 = the <c>--perf</c> window everywhere.
    /// </summary>
    public int PerfCpuWarmupFrames { get; init; }
    public int PerfCpuMeasuredFrames { get; init; }

    /// <summary>Runs without the validation layers (performance measurements).</summary>
    public bool NoValidation { get; init; }

    /// <summary>Hide the game UI's renderer (<c>VulkanUiRenderer.Visible</c>) up to and including this frame; 0 = never.</summary>
    public uint UiHiddenUntilFrame { get; init; }

    /// <summary>Limit updates to this rate while rendering unthrottled (several renders per update); 0 = off.</summary>
    public int UpdateRate { get; init; }

    /// <summary>Turns <c>CastsShadows</c> off on every light (measures what the shadow pass costs).</summary>
    public bool NoShadows { get; init; }

    /// <summary>Runs the depth prepass every frame (<c>RenderServer.ForceDepthPrepass</c>, ADR 0163).</summary>
    public bool Prepass { get; init; }

    /// <summary>
    /// G10 <c>--profile</c>: the profiler records from the first frame (and the showcase expands the overlay's Profiler
    /// section); the result reports GPU zones, top CPU scopes and the zone checks.
    /// </summary>
    public bool Profile { get; init; }

    /// <summary>G10 <c>--stream</c> (gamehost): streams profiler frames to an editor-link server in this process.</summary>
    public bool Stream { get; init; }

    /// <summary>Jitters the main view's projection every frame (TAA's Halton jitter without TAA).</summary>
    public bool Jitter { get; init; }

    /// <summary>Shows the motion vectors instead of the image (<c>RenderDebugView.Velocity</c>).</summary>
    public bool VelocityView { get; init; }

    /// <summary>The renderer's anti-aliasing (<c>IVulkanContext.AntiAliasing</c>), set before the scene loads; null = the scene's.</summary>
    public AntiAliasing? AntiAliasing { get; init; }

    /// <summary>The sharpen after TAA (<c>IVulkanContext.TaaSharpness</c>); null = the default.</summary>
    public float? TaaSharpness { get; init; }

    /// <summary>ADR 0304: TAA's history at twice the output (<c>IVulkanContext.TaaSupersampledHistory</c>).</summary>
    public bool TaaSupersampledHistory { get; init; }

    /// <summary>ADR 0174: the main view's render scale (<c>IVulkanContext.Scaling3DScale</c>); null = native.</summary>
    public float? RenderScale { get; init; }

    /// <summary>ADR 0174: the upscale (<c>IVulkanContext.Scaling3DMode</c>); null = the default (bilinear).</summary>
    public Scaling3DMode? Scaling { get; init; }

    /// <summary>A <see cref="TestUpscaler"/> in DLSS's place (<c>--scaling dlss</c>); null: none.</summary>
    public TestUpscalerKind? Upscaler { get; init; }

    /// <summary>ADR 0174: RCAS's stops after FSR 1 (<c>IVulkanContext.FsrSharpness</c>); null = the default.</summary>
    public float? FsrSharpness { get; init; }

    /// <summary>ADR 0174: a frame at which the render scale changes (with <see cref="RenderScaleChange"/>); 0 = never.</summary>
    public uint RenderScaleChangeFrame { get; init; }

    /// <summary>The render scale <see cref="RenderScaleChangeFrame"/> switches to.</summary>
    public float RenderScaleChange { get; init; } = 1f;

    public static HostOptions Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
            throw new ArgumentException("Usage: <scene> --out <dir> [--capture 30,60] [--frames N] [--alloc warmup:count] [--size WxH] [--scale S] [--hidden] [--resize WxH@frame] [--toggle-vsync frame] [--quit-error frame] [--minimize frame] [--render-on-demand frame] [--input frame]");

        var options = new HostOptions { Scene = args[0], OutputDirectory = "" };
        for (var i = 1; i < args.Count; i++)
        {
            string Next() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--out":
                    options = options with { OutputDirectory = Path.GetFullPath(Next()) };
                    break;
                case "--capture":
                    options = options with
                    {
                        CaptureFrames = [.. Next().Split(',').Select(f => uint.Parse(f, CultureInfo.InvariantCulture)).Order()],
                    };
                    break;
                case "--frames":
                    options = options with { MaxFrames = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--alloc":
                    var parts = Next().Split(':');
                    options = options with
                    {
                        AllocationWarmupFrames = int.Parse(parts[0], CultureInfo.InvariantCulture),
                        AllocationMeasuredFrames = int.Parse(parts[1], CultureInfo.InvariantCulture),
                    };
                    break;
                case "--size":
                    var size = Next().Split('x');
                    options = options with
                    {
                        Width = int.Parse(size[0], CultureInfo.InvariantCulture),
                        Height = int.Parse(size[1], CultureInfo.InvariantCulture),
                    };
                    break;
                case "--scale":
                    var scale = float.Parse(Next(), CultureInfo.InvariantCulture);
                    options = options with
                    {
                        Scale = scale > 0f && float.IsFinite(scale) ? scale : throw new ArgumentException($"--scale must be positive, got {scale}."),
                    };
                    break;
                case "--hidden":
                    options = options with { Hidden = true };
                    break;
                case "--resize":
                    var resize = Next().Split('@');
                    var to = resize[0].Split('x');
                    options = options with
                    {
                        ResizeTo = (int.Parse(to[0], CultureInfo.InvariantCulture), int.Parse(to[1], CultureInfo.InvariantCulture)),
                        ResizeAtFrame = uint.Parse(resize[1], CultureInfo.InvariantCulture),
                    };
                    break;
                case "--toggle-vsync":
                    options = options with { ToggleVSyncAtFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--quit-error":
                    options = options with { QuitWithErrorAtFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--simulate-device-lost":
                    options = options with { SimulateDeviceLostAtFrame = ulong.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--minimize":
                    options = options with { MinimizeAtFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--render-on-demand":
                    options = options with { RenderOnDemandAtFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--input":
                    options = options with { InputAtFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--pipeline-cache":
                    options = options with { PipelineCacheDirectory = Path.GetFullPath(Next()) };
                    break;
                case "--count":
                    options = options with { Count = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--perf":
                    var perf = Next().Split(':');
                    options = options with
                    {
                        PerfWarmupFrames = int.Parse(perf[0], CultureInfo.InvariantCulture),
                        PerfMeasuredFrames = int.Parse(perf[1], CultureInfo.InvariantCulture),
                    };
                    break;
                case "--perf-on-cpu":
                    var perfOnCpu = Next().Split(':');
                    options = options with
                    {
                        PerfCpuWarmupFrames = int.Parse(perfOnCpu[0], CultureInfo.InvariantCulture),
                        PerfCpuMeasuredFrames = int.Parse(perfOnCpu[1], CultureInfo.InvariantCulture),
                    };
                    break;
                case "--no-validation":
                    options = options with { NoValidation = true };
                    break;
                case "--ui-hidden-until":
                    options = options with { UiHiddenUntilFrame = uint.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--update-rate":
                    options = options with { UpdateRate = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--no-shadows":
                    options = options with { NoShadows = true };
                    break;
                case "--prepass":
                    options = options with { Prepass = true };
                    break;
                case "--profile":
                    options = options with { Profile = true };
                    break;
                case "--stream":
                    options = options with { Stream = true };
                    break;
                case "--jitter":
                    options = options with { Jitter = true };
                    break;
                case "--velocity-view":
                    options = options with { VelocityView = true };
                    break;
                case "--aa":
                    options = options with { AntiAliasing = Enum.Parse<AntiAliasing>(Next(), ignoreCase: true) };
                    break;
                case "--taa-sharpness":
                    options = options with { TaaSharpness = float.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--taa-supersampled":
                    options = options with { TaaSupersampledHistory = true };
                    break;
                case "--render-scale":
                    options = options with { RenderScale = float.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--scaling":
                    options = options with { Scaling = Enum.Parse<Scaling3DMode>(Next(), ignoreCase: true) };
                    break;
                case "--upscaler":
                    options = options with { Upscaler = Enum.Parse<TestUpscalerKind>(Next(), ignoreCase: true) };
                    break;
                case "--fsr-sharpness":
                    options = options with { FsrSharpness = float.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--render-scale-at":
                    var change = Next().Split('@');
                    options = options with
                    {
                        RenderScaleChange = float.Parse(change[0], CultureInfo.InvariantCulture),
                        RenderScaleChangeFrame = uint.Parse(change[1], CultureInfo.InvariantCulture),
                    };
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{args[i]}'.");
            }
        }

        if (string.IsNullOrEmpty(options.OutputDirectory))
            throw new ArgumentException("--out is required.");

        // Run at least one frame past the last capture / measurement window.
        var needed = Math.Max(
            options.CaptureFrames.Length > 0 ? (int)options.CaptureFrames[^1] + 1 : 1,
            options.AllocationMeasuredFrames > 0 ? options.AllocationWarmupFrames + options.AllocationMeasuredFrames + 2 : 1);
        if (options.PerfMeasuredFrames > 0)
            needed = Math.Max(needed, options.PerfWarmupFrames + options.PerfMeasuredFrames + 2);
        return options with { MaxFrames = Math.Max(options.MaxFrames, needed) };
    }
}
