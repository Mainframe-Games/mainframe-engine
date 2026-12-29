using System.Diagnostics;
using Silk.NET.Core;
using Silk.NET.Input;
using Silk.NET.Input.Sdl;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Sdl;
using StbImageSharp;

namespace MainframeEngine;

public struct EngineOptions()
{
    public required string GameName;
    public RenderingBackend RenderingBackend = RenderingBackend.Vulkan;
    /// <summary>Initial window size in points (OS points, or layout points when <see cref="ContentScale"/> is fixed).</summary>
    public Vector2D<int> WindowSize = new(800, 600);

    /// <summary>
    /// How the window opens (<see cref="IWindowControl.Mode"/>): <see cref="MainframeEngine.WindowMode.Windowed"/> (the
    /// default here) at <see cref="WindowSize"/>, or maximized or fullscreen once it has been placed. Games get their
    /// project's <see cref="WindowSettings.Mode"/> (maximized unless the project says otherwise).
    /// </summary>
    public WindowMode WindowMode = WindowMode.Windowed;
    public string? IconPath;

    /// <summary>
    /// Linux: the window's application id (X11 <c>WM_CLASS</c>, Wayland <c>app_id</c>). Desktop shells match it to the
    /// <c>.desktop</c> file of the same name (or its <c>StartupWMClass</c>) for the task bar icon and launcher grouping.
    /// Null (default) keeps Silk.NET's default. Silk.NET hands it to SDL as it creates the window (<c>SDL_VIDEO_X11_WMCLASS</c>,
    /// which sdl2-compat also sends as the Wayland <c>app_id</c>). Ignored on other platforms.
    /// </summary>
    public string? AppId;

    /// <summary>
    /// Fixed content scale: pixels per point of <see cref="WindowSize"/>. When greater than zero the framebuffer (swapchain,
    /// frame captures) is exactly <see cref="WindowSize"/> × <see cref="ContentScale"/> pixels on any display: the OS window
    /// is sized for the backing scale of the display it lands on (a 2× Retina window gets half the points of a 1× monitor's
    /// one), and the UI's dp ratio uses this scale instead of the display's. Start-up fails when the window cannot
    /// reach that size (a fractional display scale that does not divide it). 0 (default) follows the display: the window
    /// is <see cref="WindowSize"/> OS points and the framebuffer whatever that is in pixels. Render tests and QA captures
    /// set it so their images do not depend on the monitor.
    /// </summary>
    public float ContentScale;

    /// <summary>Starts with vertical sync on; toggle at runtime with <see cref="IRenderer.VSync"/>.</summary>
    public bool VSync = true;

    /// <summary>
    /// Renders only on demand (tools, not games): between frames the loop blocks on window events unless something asked
    /// for a frame through <see cref="SceneTree.Frames"/>. Every input and window event still produces a frame, and the
    /// game UI asks for its own (transitions, the caret blink). Off by default. See
    /// <c>docs/engine/engine-lifecycle.md#render-on-demand</c>.
    /// </summary>
    public bool RenderOnDemand;

    /// <summary><see cref="SceneTree.LoadsCellsHere"/>: for runs that have to repeat.</summary>
    internal bool LoadsCellsHere;

    /// <summary>
    /// Per-pass GPU breadcrumbs (G15): each pass writes the frame number into a small host-visible buffer at its start and
    /// end, so a lost device (<see cref="VulkanDeviceLostException"/>) names the passes the GPU was in. About twenty small
    /// commands a frame, no allocation. Default on (<c>crash.gpuBreadcrumbs</c>).
    /// </summary>
    public bool GpuBreadcrumbs = true;

    /// <summary>Tests: the renderer throws <see cref="VulkanDeviceLostException"/> after submitting this frame (0: never).</summary>
    internal ulong SimulateDeviceLostAtFrame;

    /// <summary>Tests: runs <see cref="Scaling3DMode.Dlss"/> instead of DLSS. The renderer disposes it.</summary>
    internal TemporalUpscaler? Upscaler;

    /// <summary>Tests: false leaves DLSS alone where it is installed.</summary>
    internal bool FindDlss = true;

    /// <summary>
    /// Enables the Khronos validation layers when they are installed. Messages are counted by
    /// <see cref="IVulkanContext.Validation"/>. Defaults to on in Debug builds of the engine and off in
    /// Release; set it explicitly to override (render tests force it on).
    /// </summary>
    public bool EnableValidation = DefaultEnableValidation;

    /// <summary>Validation default for this engine build: true in Debug, false in Release.</summary>
    public const bool DefaultEnableValidation =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>
    /// Allows <see cref="Engine.CaptureFrame"/>. The swapchain gains transfer-source usage, which some
    /// drivers (MoltenVK) render slightly slower to, so it is opt-in.
    /// </summary>
    public bool EnableFrameCapture;

    /// <summary>
    /// Screen-space anti-aliasing the renderer starts with (default <see cref="MainframeEngine.AntiAliasing.None"/>);
    /// change it at runtime with <see cref="IVulkanContext.AntiAliasing"/>. Games set <c>rendering.antiAliasing</c>.
    /// </summary>
    public AntiAliasing AntiAliasing = AntiAliasing.None;

    /// <summary>
    /// The sharpen after TAA the renderer starts with, 0–1 (<see cref="IVulkanContext.TaaSharpness"/>, ADR 0166). Games set
    /// <c>rendering.taaSharpness</c>.
    /// </summary>
    public float TaaSharpness = IVulkanContext.DefaultTaaSharpness;

    /// <summary>
    /// TAA's history at twice the output resolution (<see cref="IVulkanContext.TaaSupersampledHistory"/>, ADR 0304). Games
    /// set <c>rendering.taaSupersampledHistory</c>.
    /// </summary>
    public bool TaaSupersampledHistory;

    /// <summary>
    /// Draws each frame on a thread of its own while the next one is simulated (<see cref="Engine.PipelinedFrames"/>, off by
    /// default). Games set <c>rendering.pipelinedFrames</c>.
    /// </summary>
    public bool PipelinedFrames;

    /// <summary>
    /// Creates the window visible. Tests may hide it where the platform still presents. On macOS a hidden window also makes
    /// the process a background app (no Dock icon, never activated: <see cref="MacBackgroundApp"/>).
    /// </summary>
    public bool WindowVisible = true;

    /// <summary>
    /// Closes the engine after this many rendered frames; 0 runs until the window closes. Frames rendered while the tree is
    /// loading a scene (<see cref="SceneTree.IsLoading"/>: an asynchronous scene change and its loading screen) do not count.
    /// </summary>
    public int MaxFrames;

    /// <summary>
    /// When greater than zero, every update receives this delta time instead of wall-clock time, so
    /// simulation and animation are deterministic (golden-image tests, QA captures).
    /// </summary>
    public double FixedDeltaTime;

    /// <summary>Fixed rate of <see cref="Ecs.Schedule.FixedUpdate"/> and the physics servers (M2).</summary>
    public int PhysicsTicksPerSecond = 60;

    /// <summary>The tree's starting <see cref="SceneTree.TimeScale"/> (<c>--time-scale</c>; default 1).</summary>
    public float TimeScale = 1f;

    /// <summary>3D physics project settings (gravity, solver, threading) for the <see cref="PhysicsServer3D"/>.</summary>
    public PhysicsSettings3D Physics3D = new();

    /// <summary>2D physics project settings (gravity, <see cref="PhysicsSettings2D.PixelsPerMeter"/>) for the <see cref="PhysicsServer2D"/>.</summary>
    public PhysicsSettings2D Physics2D = new();

    /// <summary>Draw every collision shape each frame (Godot's "Visible Collision Shapes"); toggle later on the physics servers.</summary>
    public bool DebugCollisionShapes;

    /// <summary>Start with the navigation debug draw on (grids, agent paths and targets; <see cref="NavigationServer2D.DebugDrawEnabled"/>).</summary>
    public bool DebugNavigation;

    /// <summary>
    /// The game's Steam app id; when non-zero the engine registers a <see cref="SteamServer"/> (Steam stays
    /// optional: it is inert when Steam cannot start). 0 (default) leaves Steam alone.
    /// </summary>
    public uint SteamAppId;

    /// <summary>
    /// Development runs: write <c>steam_appid.txt</c> next to the app so Steam starts without the game being launched by
    /// Steam (<see cref="Steam.TryInitialize"/>). Never set it for shipped builds.
    /// </summary>
    public bool SteamWriteDevAppIdFile;

    /// <summary>
    /// Audio (M7): the engine registers an <see cref="AudioServer"/> when <see cref="AudioOptions.Enabled"/>. Without a
    /// usable device it runs on the silent null device; startup never fails because of audio.
    /// </summary>
    public AudioOptions Audio = new();

    /// <summary>
    /// Registers the game UI server (<see cref="UiServer"/>, RmlUi; M8). Default on. Start-up fails with a clear
    /// error when the native RmlUi library is missing or incompatible.
    /// </summary>
    public bool EnableUi = true;

    /// <summary>UI server options (fonts, hot reload, source content folders); null uses the defaults.</summary>
    public UiServerOptions? Ui;

    /// <summary>Shows the developer overlay (RmlUi, F12) at start-up; F12 toggles it at runtime (<see cref="Engine.DevOverlayVisible"/>).</summary>
    public bool DevOverlayVisible;

    /// <summary>
    /// Starting locale (<c>es</c>, <c>pt_BR</c>), typically from the player's settings. Null picks the OS UI language
    /// when catalogs exist for it, otherwise <see cref="Localization.LocalizationOptions.SourceLocale"/> (M9).
    /// </summary>
    public string? Locale;

    /// <summary>Catalog location, domain, source locale and fallbacks for <see cref="Localization.Tr"/>; null uses the defaults.</summary>
    public Localization.LocalizationOptions? Localization;

    /// <summary>
    /// The frame profiler's settings (G10, <see cref="MainframeEngine.Profiler"/>): history size, GPU zones, recording from
    /// the first frame (<c>--profile</c>).
    /// </summary>
    public ProfilerOptions Profiler = new();
}

public abstract class Engine : IDisposable
{
    private ExitCode _exitCode;
    private bool _minimisedFrame;     // this iteration rendered nothing: the window is minimised
    private bool _frameSkipped;       // this iteration's frame did not start (swapchain rebuilt)
    private double _discardedWait;    // seconds blocked with no deadline since the last update (render on demand)
    private bool _quitRequested;      // Quit() called; the window closes after this iteration's render
    private bool _closePutOff;
    private bool _toolMayWait; // the player asked to quit, in the game: a debug client or the end of a run is not kept waiting
    private GameTime _gameTime;
    private readonly FPSCounter _fps = new();
    private int _renderedFrames;
    private int _loadedFrames; // rendered while the tree was not loading a scene (MaxFrames, ADR 0183)
    private bool _loadingFrame; // the tree was loading when this frame's update began
    private InputRouter? _inputRouter; // M2: routes window input into the scene tree
    private int _profilerToken;        // G10: --profile records from the first frame
    private float _frameCpuMs = float.NaN; // the last rendered frame's CPU and wait times, for the profiler's frame record
    private float _frameWaitMs;
    private EngineCounters.State _counterState;
    private SdlEventBatch? _sdlEvents; // ADR 0139: Silk's event pump without its per-frame enumerator box

    public IWindow Window { get; }
    public IInputContext InputContext { get; private set; } = null!;
    public IRenderer Renderer { get; private set; } = null!;

    /// <summary>The game UI server (null when <see cref="EngineOptions.EnableUi"/> is off or before <see cref="OnLoad"/>).</summary>
    public UiServer? Ui => Servers.Get<UiServer>();

    /// <summary>
    /// Whether the developer overlay (the in-engine <c>DevOverlay</c>) is drawn. F12 toggles it.
    /// The game UI is unaffected.
    /// </summary>
    public bool DevOverlayVisible
    {
        get => _devOverlayVisible;
        set
        {
            _devOverlayVisible = value;
            if (DevOverlay is not null)
                DevOverlay.Visible = value;
        }
    }

    private bool _devOverlayVisible;

    /// <summary>The RmlUi developer overlay (F12; null when <see cref="EngineOptions.EnableUi"/> is off or before <see cref="OnLoad"/>).</summary>
    public DevOverlay? DevOverlay { get; private set; }

    /// <summary>The key that toggles <see cref="DevOverlayVisible"/>.</summary>
    public Key DevOverlayKey { get; set; } = Key.F12;

    /// <summary>
    /// The key that opens and closes edit mode, as Ctrl+Shift+E does (docs/tools/edit-mode.md). Only Debug builds of a game have edit mode; in others it does
    /// nothing. <see cref="Key.Unknown"/> for neither.
    /// </summary>
    public Key EditModeKey { get; set; } = Key.F9;

    private (string Song, string? View)? _studioRequest; // no song: an empty one
    private bool _toggleEditMode; // at the next update: a key and a button of the overlay come in the middle of something

    // --- M2 scene tree ------------------------------------------------------------------------------
    // The engine owns a SceneTree and runs it every frame (the RenderServer draws its
    // root world). An empty tree costs nothing.

    /// <summary>The engine-owned scene tree: the game's <see cref="SceneTree.World"/> and its current scene.</summary>
    public SceneTree Tree { get; }

    /// <summary>The tree's root viewport.</summary>
    public SceneViewport Root => Tree.Root;

    /// <summary>
    /// Multiplayer for <see cref="Tree"/> (M5): host with <see cref="Networking.MultiplayerApi.Host"/>, join with
    /// <see cref="Networking.MultiplayerApi.Connect"/>. Registered in <see cref="OnLoad"/>; idle until started.
    /// </summary>
    public Networking.MultiplayerApi Multiplayer { get; private set; } = null!;

    /// <summary>Engine servers (the <see cref="RenderServer"/> exists after <see cref="OnLoad"/>).</summary>
    public ServerRegistry Servers => Tree.Servers;

    private EngineOptions EngineOptions { get; }

    /// <summary>Number of frames rendered and presented so far (skipped frames are not counted).</summary>
    public int RenderedFrameCount => _renderedFrames;

    /// <summary>
    /// The rendered frames that were not loading frames (<see cref="SceneTree.IsLoading"/> when their update began): what
    /// <see cref="EngineOptions.MaxFrames"/> counts.
    /// </summary>
    public int LoadedFrameCount => _loadedFrames;

    /// <summary>
    /// CPU time of the last rendered frame, in milliseconds: its update (<see cref="OnHostUpdate"/>,
    /// the scene tree tick) and render (draw-list build, shadow/offscreen/main/overlay command recording, submit),
    /// without the time the renderer was blocked on the GPU or the swapchain
    /// (<see cref="IVulkanContext.LastFrameWaitMilliseconds"/>). Unlike the wall-clock frame time it does not depend on
    /// how fast the GPU is (on a CPU rasterizer such as lavapipe, the GPU wait dominates).
    /// </summary>
    public double LastFrameCpuMilliseconds { get; private set; }

    private long _updateTicks; // Stopwatch ticks of the updates since the last rendered frame

    // --- The render lane (ADR 0437) -----------------------------------------------------------------
    private RenderLane? _lane; // from the first frame that is drawn on it
    private bool _frameOnLane; // it has a frame that CompleteFrame did not see yet
    private bool _frameStarted; // the last recording drew something
    private bool _captureOnLane;
    private long _recordTicks;
    private GameTime _recordedTime; // of the frame being recorded: the next update has its own

    /// <summary>
    /// Records, submits and presents each frame on a thread of its own, while the main thread already runs the fixed steps and the
    /// <see cref="Ecs.Schedule.Update"/> systems of the next one: more frames per second in worlds that cost CPU time on both sides.
    /// What is drawn, and what the world comes to, stays the same; a frame reaches the screen up to one frame later than without.
    /// Can be changed at any time. See <c>docs/rendering/pipelined-frame.md</c>.
    /// </summary>
    public bool PipelinedFrames { get; set; }

    /// <summary>
    /// CPU time the last finished frame took to record and submit, in milliseconds, without waiting for the GPU or the display.
    /// With <see cref="PipelinedFrames"/> it is the render thread's; otherwise it is part of <see cref="LastFrameCpuMilliseconds"/>.
    /// </summary>
    public double LastFrameRecordMilliseconds { get; private set; }

    /// <summary>Frames recorded beside an update so far (tests, diagnostics).</summary>
    internal int OverlappedFrameCount { get; private set; }

    /// <summary>Of those, the ones whose update waited for the recording before its end (docs/rendering/pipelined-frame.md#what-waits-earlier).</summary>
    internal long EarlyJoinCount => _lane?.EarlyJoinCount ?? 0;

    public string GameName => EngineOptions.GameName;
    public RenderingBackend RenderingBackend => EngineOptions.RenderingBackend;
    public Vector2D<int> WindowSize => EngineOptions.WindowSize;
    public string? IconPath => EngineOptions.IconPath;

    /// <summary>The VSync the renderer is created with (<see cref="EngineOptions.VSync"/>).</summary>
    internal bool StartVSync => EngineOptions.VSync;

    /// <summary>
    /// Framebuffer size in pixels — what the swapchain, viewports and aspect ratios use. On HiDPI
    /// displays this is larger than <see cref="Silk.NET.Windowing.IWindowProperties.Size"/> (points); prefer it over
    /// <see cref="Silk.NET.Windowing.IView.FramebufferSize"/>, which SDL reports in points for Vulkan windows.
    /// </summary>
    public Vector2D<int> FramebufferSize => WindowPixels.FramebufferSize(Window);

    /// <summary>
    /// Pixels per layout point: <see cref="EngineOptions.ContentScale"/> when fixed, otherwise the display's backing scale
    /// (framebuffer pixels per OS window point, 2 on Retina).
    /// </summary>
    public float ContentScale => WindowPixels.ContentScale(Window, FramebufferSize, EngineOptions.ContentScale);

    /// <summary>
    /// Resizes the window to <paramref name="size"/> points. With a fixed <see cref="EngineOptions.ContentScale"/> these are
    /// layout points and the framebuffer becomes exactly <paramref name="size"/> × that scale pixels on any display (or this
    /// throws); otherwise they are OS window points. The swapchain is rebuilt on the next frame.
    /// </summary>
    public void ResizeWindow(Vector2D<int> size)
    {
        if (size.X <= 0 || size.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(size), size, "The window size must be positive.");
        if (EngineOptions.ContentScale > 0f)
            EnsureFramebufferSize(WindowPixels.PixelsFor(size, EngineOptions.ContentScale));
        else
            Window.Size = size;
    }

    /// <summary>
    /// Caps the frame rate. Set to 0 for unlimited.
    /// Has no effect when VSync is enabled (the display refresh rate governs timing).
    /// </summary>
    public int MaxFPS
    {
        get => (int)Window.FramesPerSecond;
        set
        {
            Window.FramesPerSecond = value > 0 ? value : 0;
            Window.UpdatesPerSecond = value > 0 ? value : 0;
        }
    }

    protected Engine(in EngineOptions engineOptions)
    {
        if (!float.IsFinite(engineOptions.ContentScale) || engineOptions.ContentScale < 0f)
            throw new ArgumentOutOfRangeException(nameof(engineOptions), engineOptions.ContentScale,
                $"{nameof(EngineOptions)}.{nameof(EngineOptions.ContentScale)} must be 0 (the display's) or a positive scale.");
        EngineOptions = engineOptions;
        PipelinedFrames = engineOptions.PipelinedFrames;
        DevOverlayVisible = engineOptions.DevOverlayVisible;
        // G10: the profiler records this thread's frames; --profile holds it from the first frame.
        MainframeEngine.Profiler.Configure(engineOptions.Profiler ?? new ProfilerOptions());
        MainframeEngine.Profiler.SetMainThread();
        EngineCounters.EnsureRegistered();
        if (engineOptions.Profiler?.RecordFromStart == true)
            _profilerToken = MainframeEngine.Profiler.Acquire();
        // M9: catalogs load before any game code runs, so constructors and OnLoad can translate.
        Localization.Tr.Configure(engineOptions.Localization ?? new Localization.LocalizationOptions(), engineOptions.Locale);
        Tree = new SceneTree { PhysicsTicksPerSecond = engineOptions.PhysicsTicksPerSecond, TimeScale = engineOptions.TimeScale, LoadsCellsHere = engineOptions.LoadsCellsHere }; // M2
        Tree.Frames.OnDemand = engineOptions.RenderOnDemand;
        MainframeEngine.Input.Current = Tree.Input; // M10: Input.IsActionPressed(...) reads the engine's tree
        Tree.QuitRequested += code =>
        {
            _toolMayWait = true;
            Quit((ExitCode)code);
        };
        Tree.CanCaptureFrame = engineOptions.EnableFrameCapture;
        Tree.CaptureRequested += CaptureFrame;

        // macOS: a hidden window (tests, --hidden, QA) must not turn the process into a Dock app that takes focus.
        if (!engineOptions.WindowVisible)
            MacBackgroundApp.Apply();

        // Linux: Silk.NET cannot find package natives (libSDL2) in runtimes/linux-x64/native on its own.
        SilkNativeResolver.Install();
        UseSdl();

        // macOS: SDL can't find the Vulkan loader on its own (dyld no longer searches
        // /usr/local/lib for leaf-name dlopen) — hand it one before the window is created.
        VulkanLoaderBootstrap.Initialize();

        var windowOptions = WindowOptions.DefaultVulkan with
        {
            Title = $"{engineOptions.GameName} ({engineOptions.RenderingBackend})",
            API = WindowOptions.DefaultVulkan.API with { Version = new APIVersion(1, 2) },
            Size = engineOptions.WindowSize,
            IsVisible = engineOptions.WindowVisible,
            WindowClass = engineOptions.AppId ?? WindowOptions.DefaultVulkan.WindowClass,
        };

        try
        {
            Window = Silk.NET.Windowing.Window.Create(windowOptions) ?? throw new InvalidOperationException("Failed to create the window.");
        }
        catch (PlatformNotSupportedException e)
        {
            // Silk reports only "not applicable" — surface SDL's own reason (missing video driver, display, …).
            throw new PlatformNotSupportedException($"{e.Message} SDL: {DescribeSdlFailure()}", e);
        }
        var windowControl = new SilkWindowControl(Window, this);
        Tree.Window = windowControl;
        Window.Load += PlaceWindow;
        Window.Load += ApplyStartMode;
        Window.Load += OnLoad;
        Window.FramebufferResize += OnFramebufferResize;
        Window.Update += OnUpdate;
        Window.Render += OnRender;
        Window.Closing += OnClosing;
        // OS drag and drop: SDL's DROPFILE events, collected by Silk until DROPCOMPLETE (Godot's files_dropped).
        Window.FileDrop += paths => Tree.NotifyFilesDropped(paths, windowControl.PointerInWindow() ?? System.Numerics.Vector2.Zero);
    }

    /// <summary>
    /// Windowing and input run on SDL2 (Silk.NET's SDL backend). Registered explicitly rather than
    /// discovered by reflection, so trimmed/AOT builds keep the backend; GLFW is not referenced.
    /// </summary>
    private static void UseSdl()
    {
        SdlWindowing.RegisterPlatform();
        SdlInput.RegisterPlatform();
        Silk.NET.Windowing.Window.PrioritizeSdl();
        // macOS: the click that activates the window reaches the game too (SDL drops it by default), so a button clicked
        // after switching back to the game reacts on the first click.
        Silk.NET.SDL.SdlProvider.SDL.Value.SetHint("SDL_MOUSE_FOCUS_CLICKTHROUGH", "1");
    }

    private static string DescribeSdlFailure()
    {
        try
        {
            var sdl = Silk.NET.SDL.SdlProvider.SDL.Value;
            return sdl.GetErrorS() is { Length: > 0 } error ? error : "SDL loaded but reported no error";
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }

    // Runs when the window exists, before OnLoad creates the swapchain. Monitors can only be queried once the window
    // exists, and there may be none at all (a sleeping display on macOS, some headless X servers).
    private void PlaceWindow()
    {
        if (EngineOptions.ContentScale <= 0f)
        {
            CenterWindow();
            return;
        }

        var pixels = WindowPixels.PixelsFor(EngineOptions.WindowSize, EngineOptions.ContentScale);
        WindowPixels.ResizeToPixels(Window, pixels); // size for this display first, so centring uses the final size
        CenterWindow();
        EnsureFramebufferSize(pixels); // centring may have moved it to a display of another scale
    }

    // After placing, so restoring a maximized window returns to the centred WindowSize.
    private void ApplyStartMode()
    {
        if (EngineOptions.WindowMode != WindowMode.Windowed && EngineOptions.WindowVisible && Tree.Window is { } window)
            window.Mode = EngineOptions.WindowMode;
    }

    private void CenterWindow()
    {
        if (Window.Monitor is { } monitor)
            Window.Center(monitor);
    }

    private void EnsureFramebufferSize(Vector2D<int> pixels)
    {
        var reached = WindowPixels.ResizeToPixels(Window, pixels);
        if (reached != pixels)
            throw new InvalidOperationException(
                $"{nameof(EngineOptions)}.{nameof(EngineOptions.ContentScale)} {EngineOptions.ContentScale} asks for a {pixels.X}x{pixels.Y} px " +
                $"framebuffer, but the window ({Window.Size.X}x{Window.Size.Y} pt) is {reached.X}x{reached.Y} px on this display.");
    }

    protected virtual void OnLoad()
    {
        _sdlEvents = SdlEventBatch.TryInstall(Window); // after Silk's RegisterCallbacks (the window is initialized)
        Tree.Frames.Wake = PushWakeEvent; // render on demand: a request from any thread wakes the blocked loop
        InputContext = Window.CreateInput();
        Log.Info($"[Window] SDL window {Window.Size.X}x{Window.Size.Y} pt, framebuffer {FramebufferSize.X}x{FramebufferSize.Y} px" +
                 (EngineOptions.ContentScale > 0f ? $" (fixed content scale {EngineOptions.ContentScale})" : ""));

        string? noDlss = null;
        var upscaler = EngineOptions.Upscaler ?? (EngineOptions.FindDlss ? DlssUpscaler.TryCreate(GameName, out noDlss) : null);
        Renderer = new VulkanRenderer(Window, new VulkanRendererOptions
        {
            EnableValidation = EngineOptions.EnableValidation,
            VSync = EngineOptions.VSync,
            EnableFrameCapture = EngineOptions.EnableFrameCapture,
            AntiAliasing = EngineOptions.AntiAliasing,
            TaaSharpness = EngineOptions.TaaSharpness,
            TaaSupersampledHistory = EngineOptions.TaaSupersampledHistory,
            GpuBreadcrumbs = EngineOptions.GpuBreadcrumbs,
            SimulateDeviceLostAtFrame = EngineOptions.SimulateDeviceLostAtFrame,
            Profiler = EngineOptions.Profiler,
            Upscaler = upscaler,
            NoUpscalerReason = noDlss,
        });

        // Servers are disposed in reverse registration order (after the tree is freed): UI, physics, audio, multiplayer,
        // Steam, then the render server last, so nothing outlives what it depends on (the UI's GPU objects go while the
        // renderer is alive; multiplayer's Steam transport on SteamServer; the world is gone before any
        // server goes). Frame servers run in this order too.
        Servers.Register(new RenderServer(Renderer));
        if (EngineOptions.SteamAppId != 0)
            Servers.Register(new SteamServer(EngineOptions.SteamAppId, EngineOptions.SteamWriteDevAppIdFile));
        // M5: replication for the engine's tree; idle (no network) until StartServer/StartClient.
        Multiplayer = Networking.MultiplayerApi.Attach(Tree);
        if (EngineOptions.Audio.Enabled)
            RegisterAudioServer(EngineOptions.Audio);
        // M6: physics servers, stepped by the tree's fixed tick; they create a space per world on demand.
        Servers.Register(new PhysicsServer3D(EngineOptions.Physics3D) { DebugDrawEnabled = EngineOptions.DebugCollisionShapes });
        Servers.Register(new PhysicsServer2D(EngineOptions.Physics2D) { DebugDrawEnabled = EngineOptions.DebugCollisionShapes });
        // G3a: navigation syncs after the physics step (registered after it) and draws its debug lines per frame.
        Servers.Register(new NavigationServer2D { DebugDrawEnabled = EngineOptions.DebugNavigation });
        Servers.Register(new NavigationServer3D { DebugDrawEnabled = EngineOptions.DebugNavigation }); // G3.11: after PhysicsServer3D
        // 2D canvas (ADR 0111): gamma-space canvas layer composited after the tonemap, below the game UI (registered first).
        Servers.Register(new CanvasServer(Tree, () => new System.Numerics.Vector2(FramebufferSize.X, FramebufferSize.Y), Renderer));
        if (EngineOptions.EnableUi)
        {
            // M8: RmlUi game UI — sees input before the game's systems, renders after the tonemap below the dev overlay.
            var uiOptions = EngineOptions.Ui ?? new UiServerOptions();
            if (EngineOptions.ContentScale > 0f)
                uiOptions = uiOptions with { ContentScale = EngineOptions.ContentScale };
            var ui = new UiServer(Renderer, Window, InputContext, uiOptions);
            ui.CanRender = () => !IsMinimised();
            ui.RequestFrame = Tree.Frames.Request; // render on demand: hot reload wakes the loop
            Servers.Register(ui);
            DevOverlay = new DevOverlay(Tree) { Visible = DevOverlayVisible };
            Servers.Register(DevOverlay);
            DevOverlayPanels.AddBuiltIns(DevOverlay, this);
            if (EditModeLink.IsAvailable)
                DevOverlay.SetEditMode(ToggleEditMode);
            if (StudioLink.IsAvailable)
                DevOverlay.SetStudio(song => OpenStudio(song));
        }

        Action<bool>? confineMouse = Tree.Window is SilkWindowControl windowControl ? windowControl.SetMouseConfined : null;
        _inputRouter = new InputRouter(InputContext, Tree, confineMouse);
        Tree.Input.MouseModeChanged = _inputRouter.ApplyMouseMode; // ADR 0125
        // #314: focus state for games; capture waits for focus (a window opened behind another app starts unfocused).
        Tree.Input.SetWindowFocused(Tree.Window is not SilkWindowControl focusSource || focusSource.HasInputFocus);
        Window.FocusChanged += Tree.NotifyWindowFocusChanged;
        foreach (var keyboard in InputContext.Keyboards)
            keyboard.KeyDown += OnEngineKeyDown;

        SetWindowIcon(EngineOptions.IconPath);
    }

    // M7: AudioServer.Create already falls back to the null device; this guard only keeps an unexpected failure
    // (e.g. a broken bus layout resource type) from taking the game down — audio is never worth a failed startup.
    private void RegisterAudioServer(in AudioOptions options)
    {
        try
        {
            Servers.Register(AudioServer.Create(options, Tree));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"[Audio] Audio is unavailable: {e}");
        }
    }

    private void OnEngineKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        if (key == DevOverlayKey && key != Key.Unknown)
            DevOverlayVisible = !DevOverlayVisible;
        else if (EditModeKey != Key.Unknown && (key == EditModeKey || (key == Key.E && IsHeld(Key.ControlLeft, Key.ControlRight) && IsHeld(Key.ShiftLeft, Key.ShiftRight))))
            ToggleEditMode();

        bool IsHeld(Key left, Key right) => keyboard.IsKeyPressed(left) || keyboard.IsKeyPressed(right);
    }

    /// <summary>Opens or closes edit mode at the next update.</summary>
    internal void ToggleEditMode() => _toggleEditMode = true;

    /// <summary>Opens Studio at the next update, or closes it if there is no song to open.</summary>
    /// <param name="song">A song; null for the one that was open.</param>
    internal void OpenStudio(string? song = null, string? view = null) => _studioRequest = (song ?? "", view);

    private void UpdateTools(double delta)
    {
        if (_toggleEditMode)
        {
            _toggleEditMode = false;
            if (Tree.Tool is { IsOpen: true } open)
                open.Close();
            else if (Ui is not null && !Tree.IsLoading && Tree.Studio is not { IsOpen: true })
                (Tree.Tool ??= EditModeLink.Create(Tree))?.Open();
        }

        if (_studioRequest is var (song, view))
        {
            _studioRequest = null;
            if (song.Length == 0 && Tree.Studio is { IsOpen: true } studio)
                studio.Close();
            else if (Ui is not null && !Tree.IsLoading && (Tree.Studio ??= StudioLink.Create(Tree)) is { } opened)
                OpenStudio(opened, song, view);
        }

        Tree.OpenTool?.Update(delta);
        if (Tree.Tool is { IsOpen: false, IsBusy: true } busy)
            busy.Update(delta); // it has something to finish
    }

    private static void OpenStudio(IStudio studio, string song, string? view)
    {
        if (song.Length > 0)
            studio.OpenSong(song, view);
        else
            studio.Open();
    }

    private void SetWindowIcon(in string? path = null)
    {
        if (path is null)
            return;

        var img = ImageResult.FromMemory(
            ContentFiles.ReadAllBytes(ContentPaths.Resolve(path)),
            ColorComponents.RedGreenBlueAlpha
        ) ?? throw new InvalidDataException($"Failed to decode window icon '{path}'.");
        WindowIcon.ToSdlByteOrder(img.Data); // Silk's SDL icon surface reads A, B, G, R bytes (see WindowIcon)
        var ico = new RawImage(img.Width, img.Height, img.Data);
        Window.SetWindowIcon(ref ico);
    }

    protected virtual void OnFramebufferResize(Vector2D<int> newSize)
    {
        Renderer.OnResize(newSize);
    }

    private void OnUpdate(double delta)
    {
        MainframeEngine.Profiler.BeginFrame(); // G10: a frame is this update and the render after it
        var start = Stopwatch.GetTimestamp(); // before the wait, which is taken off again
        if (_captureOnLane || HostUpdateReadsFrame)
            FinishFrame();
        using var updateScope = EngineMarkers.Update.Auto();
        _loadingFrame = Tree.IsLoading; // decided once, before anything runs, so hosts counting updates agree with MaxFrames
        Tree.Frames.BeginFrame(); // render on demand: this frame answers the requests made so far
        delta = FrameRequests.DeltaAfterWait(delta, _discardedWait); // idle with nothing scheduled is a pause
        _discardedWait = 0;
        _fps.Update();
        _gameTime.DeltaTime = FrameDelta(EngineOptions.FixedDeltaTime, delta, discard: false);
        _gameTime.FrameCount = _fps.TotalFrameCount;
        _gameTime.FramesPerSecond = _fps.Fps;
        _gameTime.FramesTimeMs = _fps.Ms;

        using (EngineMarkers.HostUpdate.Auto())
        {
            OnHostUpdate(_gameTime);
        }
        _loadingFrame |= Tree.IsLoading; // a load started there (GameHost starts the scene here) makes this a loading frame
        if (_discardDelta)
        {
            _discardDelta = false;
            _gameTime.DeltaTime = FrameDelta(EngineOptions.FixedDeltaTime, delta, discard: true);
        }

        Tree.Root.SetSize(new System.Numerics.Vector2(FramebufferSize.X, FramebufferSize.Y)); // content scale (stretch) for the 2D canvas
        Tree.Root.PointScale = Window is { Size.X: > 0 } w ? FramebufferSize.X / (float)w.Size.X : 1f;
        UpdateTools(_gameTime.DeltaTime);
        _gameTime.DeltaTime = Tree.HeldDelta(_gameTime.DeltaTime);
        Tree.AdvanceShaderTime(_gameTime.DeltaTime); // before the tick: systems see the rendered clock
        Tree.Tick(_gameTime); // M2: physics steps, process, deferred calls/frees, transform sync
        if (Tree.Frames.OnDemand && Ui is { } ui && ui.NextUpdateDelay is var uiDelay and < MaxUiWakeSeconds)
            Tree.Frames.RequestIn(TimeSpan.FromSeconds(uiDelay)); // the UI's transitions, animations and caret blink
        _updateTicks += Stopwatch.GetTimestamp() - start;
    }

    private void OnRender(double delta)
    {
        _frameCpuMs = float.NaN;
        _frameWaitMs = 0f;
        using (EngineMarkers.Render.Auto())
        {
            var start = Stopwatch.GetTimestamp();
            FinishFrame(); // the last one, if it was recorded meanwhile
            RenderFrame(start);
        }

        MainframeEngine.Profiler.EndFrame(_frameCpuMs, _frameWaitMs);
        if (_frameOnLane && (_quitRequested || (EngineOptions.MaxFrames > 0 && _loadedFrames + 1 >= EngineOptions.MaxFrames)))
            FinishFrame(); // which may be the last

        // Close only between frames: SDL raises Closing synchronously inside Close(), and OnClose
        // disposes the renderer — never while a frame is being recorded or an update is running.
        var isOver = EngineOptions.MaxFrames > 0 && _loadedFrames >= EngineOptions.MaxFrames;
        if (_quitRequested && _toolMayWait && !isOver && !Tree.ToolsMayQuit())
            _quitRequested = false;
        _toolMayWait = false;
        if (_quitRequested || isOver)
        {
            Window.Close();
            return;
        }

        if (Window.IsClosing)
            return;
        if (_minimisedFrame)
            WaitForEvent(-1); // minimised: block until a window event (restore) instead of spinning
        else if (Tree.Frames.OnDemand)
            WaitUntilFrameDue();
    }

    // UI delays beyond this are "nothing scheduled" (RmlUi reports +∞, or -1 on error).
    private const double MaxUiWakeSeconds = 3600.0;

    /// <summary>
    /// Render on demand: blocks on SDL events until a frame is due (a request, a <see cref="FrameRequests.RequestFor"/>
    /// window, a <see cref="FrameRequests.RequestIn"/> time) or any event arrives; the event stays queued for Silk's pump.
    /// </summary>
    private void WaitUntilFrameDue()
    {
        var frames = Tree.Frames;
        if (_frameSkipped || Tree.IsLoading || Tree.Recorder is { IsRecording: true } || MainframeEngine.Profiler.IsRecording)
            frames.Request(); // the engine's own reasons for the next frame
        while (frames.OnDemand && !Window.IsClosing)
        {
            if (frames.IsDue(out _))
                return;
            frames.BeginWait(); // from here a request from any thread wakes the wait
            if (frames.IsDue(out var timeoutTicks))
            {
                frames.EndWait();
                return;
            }

            var woken = WaitForEvent(timeoutTicks);
            frames.EndWait();
            if (woken)
                return;
        }
    }

    /// <summary>
    /// Blocks until an SDL event is queued (true) or <paramref name="timeoutTicks"/> pass (false; −1 waits forever). Time
    /// waited forever is discarded from the next update's delta when rendering on demand (idle is a pause).
    /// </summary>
    private unsafe bool WaitForEvent(long timeoutTicks)
    {
        var start = Stopwatch.GetTimestamp();
        var ms = timeoutTicks < 0 ? -1 : (int)Math.Min(int.MaxValue, (timeoutTicks * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency);
        // A null event: SDL waits without taking it off the queue, so Silk's DoEvents still sees it.
        var woken = Silk.NET.SDL.SdlProvider.SDL.Value.WaitEventTimeout((Silk.NET.SDL.Event*)null, ms) == 1;
        if (timeoutTicks < 0 && Tree.Frames.OnDemand)
            _discardedWait += Stopwatch.GetElapsedTime(start).TotalSeconds;
        return woken;
    }

    // Wakes the loop from any thread: an SDL user event, which Silk's pump drops.
    private static unsafe void PushWakeEvent()
    {
        var wake = new Silk.NET.SDL.Event { Type = (uint)Silk.NET.SDL.EventType.Userevent };
        Silk.NET.SDL.SdlProvider.SDL.Value.PushEvent(&wake);
    }

    private bool _discardDelta;

    // Seconds of game time since start (the sum of the tree's deltas, so --fixed-fps runs are deterministic), wrapped like
    // Godot's TIME: FrameData.clip.z, which the foliage wind reads.

    /// <summary>
    /// The delta the tree ticks with: the fixed delta when there is one (every update, the first included: Godot's
    /// <c>--fixed-fps</c>), else the measured one, or zero for a discarded frame (start-up time never reaches the game).
    /// </summary>
    internal static double FrameDelta(double fixedDelta, double measured, bool discard) =>
        fixedDelta > 0 ? fixedDelta : discard ? 0 : measured;

    /// <summary>
    /// The tree ticks this frame with a zero delta (call from <see cref="OnHostUpdate"/>): for the frame that
    /// starts the game, whose delta is the start-up time (window shown after <see cref="OnLoad"/>). With a fixed delta
    /// (<c>--fixed-fps</c>) the frame keeps it, as every update does (ADR 0135).
    /// </summary>
    protected void DiscardFrameDelta() => _discardDelta = true;

    private void RenderFrame(long renderStart)
    {
        // Minimised (or no drawable area): render nothing; OnRender then blocks on window events instead of spinning the
        // loop (SDL_WaitEventTimeout: Silk's IsEventDriven polls without sleeping).
        _minimisedFrame = IsMinimised();
        _frameSkipped = false;
        if (_minimisedFrame)
        {
            Servers.Render?.ScreenGizmos.Clear(); // nothing is drawn: do not let the shapes pile up
            return;
        }

        if (Renderer is IVulkanContext vulkan)
        {
            // Auto exposure adapts over this frame's delta (ADR 0154), and to where edit mode looks while the game stands still.
            vulkan.FrameDeltaTime = (float)(Tree.OpenTool is not null ? Tree.RealDelta : _gameTime.DeltaTime);
            vulkan.Frame.Time = (float)Tree.ShaderTime;
        }

        // M3: cull and sort the scene's meshes, create/update their GPU resources (uploads join this frame).
        using (EngineMarkers.PrepareFrame.Auto())
            Servers.Render?.PrepareFrame(Root);
        if (Servers.Render is { } server)
            server.GizmoScale = ContentScale; // asks the window, which only this thread may
        _recordedTime = _gameTime;

        var renderer = Renderer as VulkanRenderer;
        if (renderer is not null)
            renderer.GpuProfiler.CpuFrame = MainframeEngine.Profiler.FrameNumber;
        if (renderer is not null && MayOverlap(renderer))
        {
            if (renderer.GpuProfiler.Enabled && MainframeEngine.Profiler.IsFrameRecording)
                MainframeEngine.Profiler.ExpectGpu(MainframeEngine.Profiler.FrameNumber);
            _lane ??= new RenderLane(RecordFrame);
            _captureOnLane = renderer.IsCaptureRequested;
            _frameOnLane = true;
            OverlappedFrameCount++;
            CountCpuTime(renderStart, 0);
            _lane.Start();
            return;
        }

        RecordFrame();
        CompleteFrame();
        if (_frameStarted)
            CountCpuTime(renderStart, Renderer is IVulkanContext context ? context.LastFrameWaitMilliseconds : 0);
    }

    // The frame's CPU time: what this thread did since the last one, without what it waited for.
    private void CountCpuTime(long renderStart, double waitMs)
    {
        if (_lane is not null)
            waitMs += Stopwatch.GetElapsedTime(0, _lane.TakeJoinTicks()).TotalMilliseconds;
        var cpuTicks = _updateTicks + Stopwatch.GetTimestamp() - renderStart;
        _updateTicks = 0;
        LastFrameCpuMilliseconds = Math.Max(0, Stopwatch.GetElapsedTime(0, cpuTicks).TotalMilliseconds - waitMs);
        _frameCpuMs = (float)LastFrameCpuMilliseconds;
        _frameWaitMs = (float)waitMs;
    }

    /// <summary>
    /// Whether <see cref="OnHostUpdate"/> uses what the last frame came to, or changes what is drawn past the engine's own ways:
    /// with <see cref="PipelinedFrames"/> it then waits for that frame.
    /// </summary>
    private protected virtual bool HostUpdateReadsFrame => true;

    // Whether the frame may be recorded beside the next update. Not when something in it is only for this thread (the window's
    // size, a recorder's stream, a game's callbacks), or when nothing is won: a tool is open, the game is held or loads.
    private bool MayOverlap(VulkanRenderer renderer) =>
        PipelinedFrames && !_quitRequested && !_loadingFrame && !Tree.IsLoading && !Tree.IsHeld && Tree.OpenTool is null && !Tree.Frames.OnDemand
        && Tree.Recorder is not { IsRecording: true } && renderer.MayRecordOnLane && Servers.Render is not { HasReadbacks: true };

    /// <summary>With <see cref="PipelinedFrames"/>: waits for the frame being recorded, and takes in what it came to. Main thread.</summary>
    private protected void FinishFrame()
    {
        if (!_frameOnLane)
            return;
        _frameOnLane = false;
        _captureOnLane = false;
        _lane!.Finish();
        CompleteFrame();
    }

    // What follows a recording, on the main thread.
    private void CompleteFrame()
    {
        var waitMs = Renderer is IVulkanContext context ? context.LastFrameWaitMilliseconds : 0;
        LastFrameRecordMilliseconds = Math.Max(0, Stopwatch.GetElapsedTime(0, _recordTicks).TotalMilliseconds - waitMs);
        if (MainframeEngine.Profiler.IsFrameRecording)
        {
            EngineCounters.RenderThread.Set((long)(LastFrameRecordMilliseconds * 1000));
            EngineCounters.Sample(Tree, Renderer as IVulkanContext, ref _counterState);
        }

        if (!_frameStarted)
            return;
        _renderedFrames++;
        if (!_loadingFrame)
            _loadedFrames++;

        if (Renderer.TryTakeCapture(out var capture))
        {
            OnFrameCaptured(capture);
            Tree.DeliverCapture(capture);
        }
    }

    // Records, submits and presents the frame that RenderFrame prepared: on this thread or on the lane's.
    private void RecordFrame()
    {
        using var recordScope = EngineMarkers.RecordFrame.Auto();
        var recordStart = Stopwatch.GetTimestamp();
        Renderer.BeginFrame();

        // For Vulkan, BeginFrame can return early without starting a frame (swapchain recreation
        // during resize / fullscreen toggle). Skip draw calls in that case.
        _frameStarted = Renderer is not IVulkanContext vk || vk.FrameStarted;
        if (_frameStarted)
        {
            // G15: per-pass GPU breadcrumbs (no-ops without them), between passes where no render pass is active.
            var crumbs = Renderer as VulkanRenderer;

            // ADR 0207: compute pre-skinning of the skinned meshes the frame prepared, before anything draws them.
            using (EngineMarkers.Skinning.Auto())
            {
                crumbs?.BeginPassMark(GpuPass.Skinning);
                Servers.Render?.SkinMeshes();
            }

            // ADR 0303: GPU particle simulation and instances, then games' compute passes (which may read them); the
            // Skinning breadcrumb covers every compute before the shadows.
            using (EngineMarkers.Particles.Auto())
            {
                Servers.Render?.SimulateParticles();
                Servers.Render?.RecordCompute(ComputeStage.BeforeShadows); // docs/shaders/compute.md: games' compute passes
                crumbs?.EndPassMark(GpuPass.Skinning);
            }

            // Shadow pass runs before the main render pass (command buffer is open, no render pass active).
            using (EngineMarkers.Shadows.Auto())
            {
                crumbs?.BeginPassMark(GpuPass.Shadows);
                OnHostShadowPass(_recordedTime);
                Servers.Render?.RenderShadows(Root); // M2: the scene tree's shadow casters
                crumbs?.EndPassMark(GpuPass.Shadows);
            }

            using (EngineMarkers.Offscreen.Auto())
            {
                crumbs?.BeginPassMark(GpuPass.Offscreen);
                Servers.Render?.RenderOffscreen(Root); // M3: sub-viewports and object-ID picking passes
                crumbs?.EndPassMark(GpuPass.Offscreen);
            }

            using (EngineMarkers.Prepass.Auto())
            {
                crumbs?.BeginPassMark(GpuPass.Prepass);
                Servers.Render?.RenderPrepass(Root); // ADR 0163: depth prepass + velocity and the AfterPrepass effects, when needed
                crumbs?.EndPassMark(GpuPass.Prepass);
            }

            // Begin the main render pass (it loads the prepass depth when there was one), then let the game draw geometry.
            using (EngineMarkers.MainPass.Auto())
            {
                (Renderer as IVulkanContext)?.BeginRenderPass();

                Servers.Render?.RenderMain(Root); // M2: sky, then the scene tree's visuals

                OnHostMainPass(_recordedTime);
            }
        }
        else
        {
            Servers.Render?.ScreenGizmos.Clear(); // skipped frame (swapchain rebuild): the overlay pass will not draw them
            _frameSkipped = true; // render on demand: the next iteration must draw it
        }

        // Tonemaps the scene target, then draws the canvas, game UI, screen gizmos and dev overlay in the overlay pass.
        Renderer.EndFrame();
        _recordTicks = Stopwatch.GetTimestamp() - recordStart;
    }

    /// <summary>
    /// Copies the frame being built in this iteration (call from
    /// <see cref="OnHostUpdate"/> or a render hook) back to the CPU once it has been rendered;
    /// <see cref="OnFrameCaptured"/> receives the pixels. Requires
    /// <see cref="EngineOptions.EnableFrameCapture"/>.
    /// </summary>
    public void CaptureFrame()
    {
        if (!EngineOptions.EnableFrameCapture)
            throw new InvalidOperationException($"Frame capture is disabled; set {nameof(EngineOptions)}.{nameof(EngineOptions.EnableFrameCapture)}.");

        Renderer.RequestCapture();
    }

    /// <summary>Receives the result of <see cref="CaptureFrame"/> after the frame has been presented.</summary>
    protected virtual void OnFrameCaptured(FrameCapture capture)
    {
    }

    /// <summary>The host's own per-frame work (GameHost's session, a tool's driver), before the scene tree's tick.</summary>
    private protected virtual void OnHostUpdate(in GameTime gameTime)
    {
    }

    // For the render tests that draw by hand; what a game shows are entities (MF2008).

    /// <summary>Shadow recording by hand (no render pass active), before the render server's shadow casters.</summary>
    private protected virtual void OnHostShadowPass(in GameTime gameTime)
    {
    }

    /// <summary>Main-pass drawing by hand, after what the render server draws.</summary>
    private protected virtual void OnHostMainPass(in GameTime gameTime)
    {
    }

    private bool IsMinimised()
    {
        if (Window.WindowState == WindowState.Minimized)
            return true;
        var size = FramebufferSize;
        return size.X <= 0 || size.Y <= 0;
    }

    // The button of the window was pressed, or the engine closes it.
    private void OnClosing()
    {
        if (!_quitRequested && !(EngineOptions.MaxFrames > 0 && _loadedFrames >= EngineOptions.MaxFrames) && !Tree.ToolsMayQuit())
        {
            _closePutOff = true;
            return;
        }

        FinishFrame();
        OnClose();
    }

    /// <summary>
    /// Frees the scene tree and servers, then disposes input and the renderer. Call <c>base.OnClose()</c>
    /// last. Keeps the exit code set by <see cref="Quit"/>.
    /// </summary>
    protected virtual void OnClose()
    {
        _lane?.Dispose();
        _lane = null;
        // M2: free the scene (its GPU objects go), then the servers and cached resources,
        // while the renderer is still alive.
        if (!_quitRequested && !(EngineOptions.MaxFrames > 0 && _loadedFrames >= EngineOptions.MaxFrames))
            Tree.NotifyCloseRequested(); // the user closed the window: the game's last chance to save (Godot's close request; not on Quit)
        Tree.Input.MouseModeChanged = null;
        if (Window is not null)
            Window.FocusChanged -= Tree.NotifyWindowFocusChanged;
        _inputRouter?.Dispose();
        _inputRouter = null;
        if (InputContext is not null)
            foreach (var keyboard in InputContext.Keyboards)
                keyboard.KeyDown -= OnEngineKeyDown;
        Tree.Tool?.Dispose();
        Tree.Tool = null;
        Tree.Studio?.Dispose();
        Tree.Studio = null;
        Jobs.CompleteAll(); // no job outlives what it reads
        Tree.Shutdown();
        Servers.Dispose();
        ResourceLoader.ClearCache();
        MainframeEngine.Profiler.Release(_profilerToken);
        _profilerToken = 0;

        InputContext?.Dispose();
        Renderer?.Dispose();
        _sdlEvents?.Uninstall(); // Silk's own handler is back before the window resets
    }

    public ExitCode Run()
    {
        try
        {
            // As Silk.NET's own Run, but a close can be put off: it notes that the window closes only after it said so, so it is told otherwise after the events.
            Window.Initialize();
            Window.Run(() =>
            {
                _lane?.Pace(); // the wait for the last frame goes before the input
                Window.DoEvents();
                if (_closePutOff)
                    (Window.IsClosing, _closePutOff) = (false, false);
                if (!Window.IsClosing)
                    Window.DoUpdate();
                if (!Window.IsClosing)
                    Window.DoRender();
            });
            Window.DoEvents();
            Window.Reset();
        }
        catch (Exception) when (NoteRunFailed())
        {
            // Never reached: the filter only records the failure (the exception keeps its stack).
        }

        return _exitCode;
    }

    // An exception left the window loop: Silk.NET still believes it is inside it, and its Dispose would throw over the
    // error being reported (G15).
    private bool _runFailed;

    private bool NoteRunFailed()
    {
        _runFailed = true;
        try
        {
            _lane?.Dispose(); // nothing is recorded while what it reads goes away
        }
        finally
        {
            FinishSaves();
        }

        return false;
    }

    // What the player was told is being saved is written, also when the game ends with an exception. Runs in the exception filter, before the process can end.
    private void FinishSaves()
    {
        try
        {
            if (Servers.Get<SaveServer>() is { } saves && !saves.Flush(SaveServer.DisposeFlushTimeout))
                Log.Warning("[Saves] Queued saves did not finish before the game ended.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"[Saves] Queued saves could not be finished: {e.Message}");
        }
    }

    /// <summary>
    /// Requests shutdown with <paramref name="exitCode"/> (returned by <see cref="Run"/>). The window
    /// closes at the end of the current iteration's render, so it is safe to call from
    /// <see cref="OnHostUpdate"/> or input handlers.
    /// </summary>
    public void Quit(in ExitCode exitCode)
    {
        _exitCode = exitCode;
        _quitRequested = true;
    }

    /// <summary>The code <see cref="Run"/> will return (set by <see cref="Quit"/>; <see cref="ExitCode.Ok"/> otherwise).</summary>
    public ExitCode CurrentExitCode => _exitCode;

    public void Dispose()
    {
        if (ReferenceEquals(MainframeEngine.Input.Current, Tree.Input))
            MainframeEngine.Input.Current = null;
        _sdlEvents?.Uninstall();
        if (!_runFailed)
        {
            Window.Dispose();
            return;
        }

        try
        {
            Window.Dispose();
        }
        catch (InvalidOperationException)
        {
            // "Cannot call Reset inside of the render loop": the loop ended with an exception; the process is ending.
        }
    }
}
