using MainframeEngine.Ecs;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// Base for render-test scenes: deterministic options (fixed 60 Hz step, validation on, capture
/// enabled, VSync off), frame captures written as PNGs, and an optional allocation measurement over a
/// window of steady-state frames.
/// </summary>
public abstract class RenderTestGame : Engine
{
    private HostOptions _host; // its allocation window is shortened on a CPU device (OnLoad)
    private readonly List<HostResult.CaptureInfo> _captures = [];
    private uint _pendingCapture;
    private long _allocationStart;
    private long? _allocatedBytes;
    // A failing window's first allocating frames (the bytes between two updates, and how long that frame took).
    private readonly uint[] _allocatingFrames = new uint[8];
    private readonly long[] _allocatingFrameBytes = new long[8];
    private readonly long[] _allocatingFrameWorkerBytes = new long[8]; // the job workers' share
    private readonly double[] _allocatingFrameMs = new double[8];
    private readonly string[] _allocatingFrameScopes = new string[8];
    private int _allocatingFrameCount;
    private long _allocationPrevious, _allocationPreviousWorkers, _allocationPreviousTimestamp;
    private readonly List<double> _frameTimes = [];
    private readonly List<double> _cpuFrameTimes = [];
    private long _lastFrameTimestamp;
    private double _shadowCpuMs, _shadowGpuMs;
    private int _perfWarmupFrames, _perfMeasuredFrames; // the --perf window, or --perf-on-cpu's on a CPU device
    private uint _quitAfterFrame; // a --perf-on-cpu run on a CPU device ends after its window; 0 = MaxFrames
    private readonly ProfileProbe _profile = new(); // G10: --profile

    protected RenderTestGame(HostOptions host) : base(CreateOptions(host))
    {
        _host = host;
        _perfWarmupFrames = host.PerfWarmupFrames;
        _perfMeasuredFrames = host.PerfMeasuredFrames;
    }

    private static EngineOptions CreateOptions(HostOptions host) => new()
    {
        GameName = $"Render test: {host.Scene}",
        WindowSize = new Vector2D<int>(host.Width, host.Height),
        // Captures are Width×Height × Scale pixels on any display (1× monitor, 2× Retina), so goldens do not depend on it.
        ContentScale = host.Scale,
        WindowVisible = !host.Hidden,
        EnableValidation = !host.NoValidation,
        EnableFrameCapture = true,
        VSync = false,
        FixedDeltaTime = 1f / 60f,
        MaxFrames = host.MaxFrames,
        // The silent null device: CI machines have no audio device, and render tests should not make noise.
        Audio = new AudioOptions { Device = AudioDeviceMode.Null, BusLayoutPath = null },
        DevOverlayVisible = false, // scenes opt in (showcase, shadow-lights --count 2)
        Locale = "en", // never the machine's language: captures must not depend on it
        SimulateDeviceLostAtFrame = host.SimulateDeviceLostAtFrame,
        Upscaler = host.Upscaler is { } upscaler and not TestUpscalerKind.Dlss ? new TestUpscaler(upscaler) : null,
        FindDlss = host.Upscaler == TestUpscalerKind.Dlss,
        // G10. An allocation window records too, with each scope's allocations: a frame that allocates names its scopes.
        Profiler = new ProfilerOptions
        {
            RecordFromStart = host.Profile || host.AllocationMeasuredFrames > 0,
            TrackAllocations = host.AllocationMeasuredFrames > 0,
        },
    };

    protected IVulkanContext Vulkan => (IVulkanContext)Renderer;

    /// <summary>The host options (scene parameters such as <see cref="HostOptions.Count"/>).</summary>
    protected HostOptions Host => _host;

    /// <summary>Aspect of the image actually being rendered (the swapchain extent, in pixels).</summary>
    protected float AspectRatio
    {
        get
        {
            var extent = Vulkan.SwapchainExtent;
            return (float)extent.Width / Math.Max(1u, extent.Height);
        }
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        Renderer.SetClearColor(0.1f, 0.1f, 0.1f);
        if (Servers.Render is { } render)
        {
            render.ForceDepthPrepass |= _host.Prepass;
            render.ForceProjectionJitter = _host.Jitter;
            if (_host.VelocityView)
                render.DebugView = RenderDebugView.Velocity;
            // RENDER_GPU_CULLING=1 runs any render test with the main view culled on the GPU (docs/rendering/gpu-scene.md#tests).
            render.GpuCulling = System.Environment.GetEnvironmentVariable("RENDER_GPU_CULLING") == "1";
            render.OcclusionCulling = System.Environment.GetEnvironmentVariable("RENDER_OCCLUSION_CULLING") == "1"; // with the one above
            // RENDER_ORIGIN=1024,-2048 runs any render test with that render origin (docs/rendering/render-origin.md#tests).
            if (System.Environment.GetEnvironmentVariable("RENDER_ORIGIN")?.Split(',') is [var x, var z])
                render.ForcedOrigin = new System.Numerics.Vector3(float.Parse(x, System.Globalization.CultureInfo.InvariantCulture), 0f,
                    float.Parse(z, System.Globalization.CultureInfo.InvariantCulture));
        }

        PipelinedFrames = Pipelined;
        // RENDER_JOB_WORKERS=9 runs any render test with that many job workers.
        if (int.TryParse(System.Environment.GetEnvironmentVariable("RENDER_JOB_WORKERS"), System.Globalization.CultureInfo.InvariantCulture, out var workers))
            Jobs.WorkerCount = workers;
        if (_host.AntiAliasing is { } antiAliasing)
            Vulkan.AntiAliasing = antiAliasing;
        if (_host.TaaSharpness is { } sharpness)
            Vulkan.TaaSharpness = sharpness;
        if (_host.TaaSupersampledHistory)
            Vulkan.TaaSupersampledHistory = true; // ADR 0304; before TAA first runs
        if (_host.Scaling is { } scaling)
            Vulkan.Scaling3DMode = scaling;
        if (_host.RenderScale is { } scale)
            Vulkan.Scaling3DScale = scale;
        if (_host.FsrSharpness is { } fsrSharpness)
            Vulkan.FsrSharpness = fsrSharpness;

        if (_host.UpdateRate > 0)
        {
            // Renders run unthrottled, updates at UpdateRate: the UI renderer sees renders without a new update.
            Window.FramesPerSecond = 0;
            Window.UpdatesPerSecond = _host.UpdateRate;
        }

        // A CPU device only reports the timings of a --perf-on-cpu run: measure its shorter window and quit after it.
        if (_host.PerfCpuMeasuredFrames > 0 && DescribeDevice().DeviceType == nameof(Silk.NET.Vulkan.PhysicalDeviceType.Cpu))
        {
            _perfWarmupFrames = _host.PerfCpuWarmupFrames;
            _perfMeasuredFrames = _host.PerfCpuMeasuredFrames;
            _quitAfterFrame = (uint)(_perfWarmupFrames + _perfMeasuredFrames + 2);
        }

        // A CPU device measures a shorter allocation window (HostOptions.CpuAllocationMeasuredFrames) and quits after it;
        // no allocation run also captures or schedules events past its window.
        var allocationFrames = HostOptions.AllocationMeasuredFramesOn(DescribeDevice().DeviceType, _host.AllocationMeasuredFrames);
        if (allocationFrames != _host.AllocationMeasuredFrames)
        {
            _host = _host with { AllocationMeasuredFrames = allocationFrames };
            _quitAfterFrame = (uint)(_host.AllocationWarmupFrames + allocationFrames + 2);
        }

        LoadScene();
    }

    private readonly List<ShownScene> _shown = [];

    /// <summary>The world of the entities.</summary>
    protected World World => Tree.World;

    /// <summary>The environment that the main view is drawn with.</summary>
    private protected SceneEnvironment? ActiveEnvironment =>
        Tree.Root.World3D.ActiveEnvironment ?? (World.HasResource<SceneEnvironment>() ? World.Resource<SceneEnvironment>() : null); // the resource before the first frame

    /// <summary>The scene that was shown last.</summary>
    private protected ShownScene Shown => _shown[^1];

    /// <summary>Shows a scene described with the node types of 1.x as entities.</summary>
    private protected ShownScene Show(MainframeEngine.Upgrade.Node root) => Show(root, Tree.World);

    /// <summary>Shows a scene in the world of its own that a view into a texture has. The view is drawn from the next frame on.</summary>
    private protected ShownScene Show(MainframeEngine.Upgrade.Node root, OffscreenView view)
    {
        Tree.World.Spawn(new RendersTo(ResourceHandle.Of(view)));
        return Show(root, view.World);
    }

    private ShownScene Show(MainframeEngine.Upgrade.Node root, World world)
    {
        var scene = new ShownScene(world, root);
        _shown.Add(scene);
        return scene;
    }

    /// <summary>The document of a page that a scene has shown; null until it is open.</summary>
    private protected UiView? ViewOf(MainframeEngine.Upgrade.UiDocument page) => World.Resource<UiPages>().ViewOf(Shown[page]);

    /// <summary>Opens a document over the window that is only here, as text: a <see cref="UiPage"/> has a file.</summary>
    private protected UiView ShowDocument(string rml, int layer = 0)
    {
        var screen = new UiScreen { Name = GetType().Name, Layer = layer };
        Servers.Get<UiServer>()!.AddScreen(screen);
        var view = new UiView { Name = GetType().Name, Rml = rml, AutoFocus = false };
        view.Attach(screen);
        return view;
    }

    protected abstract void LoadScene();
    protected abstract void UpdateScene(in GameTime gameTime);

    /// <summary>RENDER_PIPELINED=1 runs any render test with each frame recorded beside the next update (docs/rendering/pipelined-frame.md#tests).</summary>
    internal static bool Pipelined { get; } = System.Environment.GetEnvironmentVariable("RENDER_PIPELINED") == "1";

    // A scene's update changes what the last frame is still recorded from: a missing RenderLane.Join shows. What is measured needs the whole frame.
    private protected override bool HostUpdateReadsFrame =>
        ReadsLastFrame || _host.AllocationMeasuredFrames > 0 || _perfMeasuredFrames > 0 || _host.Profile;

    /// <summary>The scene's update looks at what the last frame left in the GPU's buffers or the renderers, past the engine's ways.</summary>
    protected virtual bool ReadsLastFrame => false;

    private protected sealed override void OnHostUpdate(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;

        // Measure around whole frames: [warmup + 1, warmup + 1 + count) on this (the main) thread and the job workers.
        if (_host.AllocationMeasuredFrames > 0)
        {
            if (frame == (uint)_host.AllocationWarmupFrames + 1)
            {
                var workers = Jobs.WorkerAllocatedBytes; // first: its first read initialises the Jobs type
                _allocationStart = GC.GetAllocatedBytesForCurrentThread() + workers;
                _allocationPrevious = _allocationStart;
                _allocationPreviousWorkers = workers;
                _allocationPreviousTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            else if (frame > (uint)_host.AllocationWarmupFrames + 1 && frame <= (uint)(_host.AllocationWarmupFrames + _host.AllocationMeasuredFrames + 1))
            {
                var workers = Jobs.WorkerAllocatedBytes;
                var total = GC.GetAllocatedBytesForCurrentThread() + workers;
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (total != _allocationPrevious && _allocatingFrameCount < _allocatingFrames.Length)
                {
                    _allocatingFrames[_allocatingFrameCount] = frame - 1;
                    _allocatingFrameBytes[_allocatingFrameCount] = total - _allocationPrevious;
                    _allocatingFrameWorkerBytes[_allocatingFrameCount] = workers - _allocationPreviousWorkers;
                    _allocatingFrameMs[_allocatingFrameCount] = System.Diagnostics.Stopwatch.GetElapsedTime(_allocationPreviousTimestamp, now).TotalMilliseconds;
                    // The report allocates: its bytes are left out of the window (the gate has already failed).
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    _allocatingFrameScopes[_allocatingFrameCount++] = AllocatingScopes.Describe();
                    var reported = GC.GetAllocatedBytesForCurrentThread() - before;
                    _allocationStart += reported;
                    total += reported;
                }

                _allocationPrevious = total;
                _allocationPreviousWorkers = workers;
                _allocationPreviousTimestamp = now;
                if (frame == (uint)(_host.AllocationWarmupFrames + _host.AllocationMeasuredFrames + 1))
                    _allocatedBytes = total - _allocationStart;
            }
        }

        // Frame time: wall clock between consecutive updates (one per rendered frame, VSync off).
        if (_perfMeasuredFrames > 0)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (frame > (uint)_perfWarmupFrames + 1 && _frameTimes.Count < _perfMeasuredFrames)
            {
                _frameTimes.Add(System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalMilliseconds);
                _cpuFrameTimes.Add(LastFrameCpuMilliseconds); // the previous frame's update + render, GPU waits excluded
                if (Servers.Render?.ExistingShadows is { } shadows)
                {
                    _shadowCpuMs += shadows.LastCpuMilliseconds;
                    _shadowGpuMs += shadows.LastGpuMilliseconds;
                }
            }
            _lastFrameTimestamp = now;
        }

        // G10: after the warm-up, the profiled frames' GPU zones, top scopes and read-back latency.
        if (_host.Profile && frame > 30 && Profiler.IsRecording)
            _profile.Sample();

        if (Array.BinarySearch(_host.CaptureFrames, frame) >= 0)
        {
            _pendingCapture = frame;
            CaptureFrame();
        }

        if (_host.UiHiddenUntilFrame > 0 && Ui?.Renderer is { } ui)
            ui.Visible = frame > _host.UiHiddenUntilFrame;

        // Swapchain-recreation and shutdown hooks (frame numbers from the command line).
        if (frame == _host.ResizeAtFrame)
            ResizeWindow(new Vector2D<int>(_host.ResizeTo.Width, _host.ResizeTo.Height));
        if (frame == _host.ToggleVSyncAtFrame)
            Renderer.VSync = !Renderer.VSync;
        if (frame == _host.RenderScaleChangeFrame)
            Vulkan.Scaling3DScale = _host.RenderScaleChange; // ADR 0174: applied at the next frame's start
        if (frame == _host.QuitWithErrorAtFrame)
            Quit(ExitCode.Error);
        if (frame == _quitAfterFrame)
            Quit(ExitCode.Ok);
        RunInputScript(frame);
        RunMinimizeScript(frame);
        RunRenderOnDemandScript(frame);

        UpdateScene(gameTime);
        foreach (var scene in _shown)
            scene.Follow();

        if (_host.NoShadows && frame <= 2)
        {
            var lights = Root.World3D.Lights;
            foreach (var light in lights.DirectionalLights) light.CastsShadows = false;
            foreach (var light in lights.SpotLights) light.CastsShadows = false;
            foreach (var light in lights.PointLights) light.CastsShadows = false;
        }
    }

    /// <summary>Frames covered by the scripted right-drag (<c>--input</c>): button down, motion, button up.</summary>
    public const uint InputFrames = 22;

    private void RunInputScript(uint frame)
    {
        var start = _host.InputAtFrame;
        if (start == 0 || frame < start || frame >= start + InputFrames)
            return;
        var step = (int)(frame - start);
        var x = Window.Size.X / 2 + step * 8;
        var y = Window.Size.Y / 2;
        if (step == 0)
            QaSdl.PushMouse(Window, Silk.NET.SDL.EventType.Mousebuttondown, x, y, 0, 0);
        else if (step == (int)InputFrames - 1)
            QaSdl.PushMouse(Window, Silk.NET.SDL.EventType.Mousebuttonup, x, y, 0, 0);
        else if (step != (int)InputFrames - 2) // one quiet frame before the release
            QaSdl.PushMouse(Window, Silk.NET.SDL.EventType.Mousemotion, x, y, 8, 0);
    }

    // --minimize: minimise, count the updates and frames while minimised, restore after MinimizedSeconds.
    private const double MinimizedSeconds = 1.5;
    private long _minimizedAt;
    private bool _minimizeDone;
    private int _renderedAtSettle; // frames rendered once the minimise has taken effect
    private TimeSpan _cpuAtSettle;   // process CPU time then
    private long _settledAt;
    private System.Threading.Timer? _wakeTimer;

    private void RunMinimizeScript(uint frame)
    {
        if (_host.MinimizeAtFrame == 0)
            return;

        if (frame == _host.MinimizeAtFrame && _minimizedAt == 0 && !_minimizeDone)
        {
            Window.WindowState = Silk.NET.Windowing.WindowState.Minimized;
            _minimizedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _renderedAtSettle = -1;
            _cpuAtSettle = TimeSpan.MinValue;
            QaSdl.WakeEnabled = true;
            var windowId = QaSdl.WindowId(Window);
            _wakeTimer = new System.Threading.Timer(_ => QaSdl.WakeEventLoop(windowId), null, 100, 100);
            return;
        }

        if (_minimizedAt == 0)
            return;
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_minimizedAt).TotalSeconds;
        if (_renderedAtSettle < 0 && elapsed >= 0.5)
        {
            // The minimise (a frame or two in flight) has taken effect by now — unless the window system has no minimise
            // (a bare Xvfb without a window manager), where there is nothing to check and the run only proves it stays clean.
            _renderedAtSettle = Window.WindowState == Silk.NET.Windowing.WindowState.Minimized ? RenderedFrameCount : int.MaxValue;
            _cpuAtSettle = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            _settledAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        if (elapsed >= MinimizedSeconds)
        {
            // While minimised the engine renders nothing (it blocks on events); growth since then means it spun.
            var rendered = _renderedAtSettle == int.MaxValue ? 0 : RenderedFrameCount - _renderedAtSettle;
            if (rendered > 0)
                Fail($"{rendered} frames were rendered while the window was minimised; expected none.");
            if (_renderedAtSettle != int.MaxValue && _cpuAtSettle != TimeSpan.MinValue)
            {
                // Blocking on events, the process is near idle; Silk's IsEventDriven polled without sleeping (a full core).
                var cpu = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - _cpuAtSettle).TotalSeconds;
                var wall = System.Diagnostics.Stopwatch.GetElapsedTime(_settledAt).TotalSeconds;
                Console.WriteLine($"[Minimise] {cpu:F2} s CPU in {wall:F2} s minimised");
                if (cpu > 0.5 * wall)
                    Fail($"The process used {cpu:F2} s of CPU in {wall:F2} s while minimised; it must block, not spin.");
            }
            StopWakeTimer();
            _minimizedAt = 0;
            _minimizeDone = true;
            Window.WindowState = Silk.NET.Windowing.WindowState.Normal;
        }
    }

    // --render-on-demand: a worker thread idles, then requests frames; the main thread measures what it sees.
    private Thread? _onDemandWorker;
    private int _updateCount;
    private int _idleUpdates = -1;    // updates during the worker's idle second (written by the worker)
    private long _wakeRequestedAt;    // Stopwatch time of the worker's pending Request(), 0 = none
    private readonly List<double> _wakeLatenciesMs = [];
    private volatile bool _onDemandFinished;
    private bool _onDemandChecked;
    private const int OnDemandWakes = 5;
    private double _idleCpuSeconds;

    private void RunRenderOnDemandScript(uint frame)
    {
        Interlocked.Increment(ref _updateCount);
        if (_host.RenderOnDemandAtFrame == 0)
            return;
        if (frame == _host.RenderOnDemandAtFrame && _onDemandWorker is null)
        {
            Tree.Frames.OnDemand = true;
            _onDemandWorker = new Thread(RenderOnDemandWorker) { IsBackground = true, Name = "render-on-demand script" };
            _onDemandWorker.Start();
        }

        var requestedAt = Interlocked.Exchange(ref _wakeRequestedAt, 0);
        if (requestedAt != 0)
            _wakeLatenciesMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds);

        if (!_onDemandFinished || _onDemandChecked)
            return;
        _onDemandChecked = true;
        Console.WriteLine($"[RenderOnDemand] idle updates {_idleUpdates}, idle CPU {_idleCpuSeconds:F2} s in 1 s, wake latencies ms: {string.Join(", ", _wakeLatenciesMs.Select(l => l.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))}");
        if (_idleUpdates > 2)
            Fail($"{_idleUpdates} frames ran in 1 s of render on demand with nothing requested; expected none.");
        if (_wakeLatenciesMs.Count < OnDemandWakes)
            Fail($"{OnDemandWakes} requests from a worker thread woke {_wakeLatenciesMs.Count} frames.");
        foreach (var latency in _wakeLatenciesMs)
            if (latency > 100)
                Fail($"A request from a worker thread took {latency:F0} ms to render a frame; expected under 100 ms.");
    }

    private void RenderOnDemandWorker()
    {
        Thread.Sleep(300); // the frames in flight when it switched on
        var before = Volatile.Read(ref _updateCount);
        var cpuBefore = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        Thread.Sleep(1000);
        Volatile.Write(ref _idleUpdates, Volatile.Read(ref _updateCount) - before);
        _idleCpuSeconds = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalSeconds;
        for (var i = 0; i < OnDemandWakes; i++)
        {
            Interlocked.Exchange(ref _wakeRequestedAt, System.Diagnostics.Stopwatch.GetTimestamp());
            Tree.Frames.Request();
            Thread.Sleep(200);
        }

        _onDemandFinished = true;
        Tree.Frames.OnDemand = false; // wakes the loop; the run continues to --frames
    }

    // Stops the wake timer and waits for an in-flight callback, so no SDL call races SDL shutdown.
    private void StopWakeTimer()
    {
        QaSdl.WakeEnabled = false;
        if (_wakeTimer is null)
            return;
        using (var done = new ManualResetEvent(false))
        {
            if (_wakeTimer.Dispose(done))
                done.WaitOne();
        }

        _wakeTimer = null;
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        var path = Path.Combine(_host.OutputDirectory, $"{_host.Scene}_frame{_pendingCapture:D4}.png");
        capture.SavePng(path);
        _captures.Add(new HostResult.CaptureInfo(_pendingCapture, path, capture.Width, capture.Height));

        // With --update-rate the render count per update is unbounded: stop once every capture is taken.
        if (_host.UpdateRate > 0 && _captures.Count == _host.CaptureFrames.Length)
            Quit(ExitCode.Ok);
    }

    /// <summary>Set once the engine has shut down; includes validation messages from teardown.</summary>
    public HostResult? Result { get; private set; }

    private readonly List<string> _checkFailures = [];

    /// <summary>Records a failed scene self-check; reported in <see cref="HostResult.SceneCheckFailures"/>.</summary>
    protected void Fail(string message) => _checkFailures.Add(message);

    protected override void OnClose()
    {
        var (deviceName, driver, tag, deviceType) = DescribeDevice();
        var validation = Vulkan.Validation;
        var gpu = Vulkan.Allocator.Totals;
        var pipelineCacheBytes = Vulkan.Pipelines.LoadedBytes;
        var pipelineCacheInBackground = Vulkan.Pipelines.LoadsInBackground;
        var shaderModules = Vulkan.Shaders.Count;
        Vulkan.Vk.GetPhysicalDeviceProperties(Vulkan.PhysicalDevice, out var props);
        var meshStats = Servers.Render?.MeshStats ?? default;
        var meshPipelines = Servers.Render?.PipelineStates?.Count ?? 0;
        var sortedTimes = _frameTimes.Order().ToArray();
        var sortedCpuTimes = _cpuFrameTimes.Order().ToArray();
        var gpuProfiler = Vulkan.GpuProfiler;
        var (timestamps, encoderBoundaries, labels) = (gpuProfiler.IsSupported, gpuProfiler.SamplesAtEncoderBoundaries, gpuProfiler.HasDebugLabels);
        Dictionary<string, double> gpuZones = [];
        Dictionary<string, double> topCpu = [];
        List<string> zoneOrder = [];
        _profile.Fill(gpuZones, topCpu, zoneOrder, out var latencyMin, out var latencyMax, out var zoneErrors, out var profiledFrames);
        if (gpuZones.Count > 0)
            Console.WriteLine("[Profiler] GPU ms/frame: " + string.Join(", ", gpuZones.Select(z => $"{z.Key} {z.Value:0.000}")));
        if (topCpu.Count > 0)
            Console.WriteLine("[Profiler] top CPU self ms/frame: " + string.Join(", ", topCpu.Select(z => $"{z.Key} {z.Value:0.000}")));

        var earlyJoins = EarlyJoinCount;
        var worldHash = Tree.WorldOrNull is { } world ? new Ecs.StateHash(world).Compute() : 0;
        StopWakeTimer();
        _onDemandWorker?.Join();
        _checkFailures.AddRange(_shown.SelectMany(static scene => scene.LeftBehind()));
        DisposeScene();
        base.OnClose(); // destroys the device: leaks and in-use destruction are reported here

        Result = new HostResult
        {
            Scene = _host.Scene,
            DeviceName = deviceName,
            DeviceType = deviceType,
            Driver = driver,
            PlatformTag = tag,
            ValidationEnabled = validation.IsEnabled,
            ValidationWarnings = validation.WarningCount,
            ValidationErrors = validation.ErrorCount,
            ValidationMessages = validation.Messages,
            RenderedFrames = RenderedFrameCount,
            AllocatedBytes = _allocatedBytes,
            MeasuredFrames = _allocatedBytes is null ? 0 : _host.AllocationMeasuredFrames,
            AllocatingFrames = [.. Enumerable.Range(0, _allocatingFrameCount).Select(i => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"frame {_allocatingFrames[i]}: {_allocatingFrameBytes[i]} B ({_allocatingFrameWorkerBytes[i]} B on job workers) in {_allocatingFrameMs[i]:0.0} ms{_allocatingFrameScopes[i]}"))],
            Captures = _captures,
            ContentScale = _host.Scale,
            SceneCheckFailures = _checkFailures,
            PipelineCacheLoadedBytes = pipelineCacheBytes,
            PipelineCacheLoadsInBackground = pipelineCacheInBackground,
            GpuDeviceMemoryCount = gpu.DeviceMemoryCount,
            GpuAllocationCount = gpu.AllocationCount,
            GpuReservedBytes = (long)gpu.ReservedBytes,
            ShaderModuleCount = shaderModules,
            MaxMemoryAllocationCount = props.Limits.MaxMemoryAllocationCount,
            AverageFrameMs = sortedTimes.Length > 0 ? sortedTimes.Average() : 0,
            P95FrameMs = P95(sortedTimes),
            AverageCpuFrameMs = sortedCpuTimes.Length > 0 ? sortedCpuTimes.Average() : 0,
            P95CpuFrameMs = P95(sortedCpuTimes),
            PerfMeasuredFrames = sortedTimes.Length,
            OverlappedFrames = OverlappedFrameCount,
            EarlyJoins = earlyJoins,
            WorldHash = worldHash,
            Configuration = BuildConfiguration,
            MeshInstances = meshStats.Instances,
            MeshGpuInstances = meshStats.GpuInstances,
            MeshDrawCalls = meshStats.DrawCalls,
            MeshShadowDrawCalls = meshStats.ShadowDrawCalls,
            ShadowCpuMs = sortedTimes.Length > 0 ? _shadowCpuMs / sortedTimes.Length : 0,
            ShadowGpuMs = sortedTimes.Length > 0 ? _shadowGpuMs / sortedTimes.Length : 0,
            MeshPipelines = meshPipelines,
            GpuZones = gpuZones,
            TopCpuScopes = topCpu,
            GpuZoneOrder = zoneOrder,
            GpuReadbackLatencyMin = latencyMin,
            GpuReadbackLatencyMax = latencyMax,
            GpuZoneErrors = zoneErrors,
            ProfiledFrames = profiledFrames,
            GpuTimestampsSupported = timestamps,
            GpuSamplesAtEncoderBoundaries = encoderBoundaries,
            GpuDebugLabels = labels,
            ProfilerUnbalancedScopes = Profiler.UnbalancedScopes,
            ProfilerDroppedEvents = Profiler.DroppedEvents,
        };
    }

    protected abstract void DisposeScene();

    private static double P95(double[] sorted) =>
        sorted.Length > 0 ? sorted[(int)Math.Min(sorted.Length - 1, Math.Ceiling(sorted.Length * 0.95) - 1)] : 0;

    private const string BuildConfiguration =
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    private (string Name, string Driver, string Tag, string DeviceType) DescribeDevice() => DescribeDevice(Vulkan);

    /// <summary>The device's name, driver, golden folder tag (<see cref="HostResult.PlatformTag"/>) and type.</summary>
    internal static (string Name, string Driver, string Tag, string DeviceType) DescribeDevice(IVulkanContext vulkan)
    {
        var gpu = ((IRenderer)vulkan).Gpu ?? throw new InvalidOperationException("The renderer has not picked a device yet.");
        return (gpu.Name, gpu.Driver, gpu.DriverTag, gpu.Type);
    }
}
