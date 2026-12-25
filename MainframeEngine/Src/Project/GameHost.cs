using System.Reflection;

namespace MainframeEngine;

/// <summary>
/// Runs a game project without an <see cref="Engine"/> subclass: reads <c>project.mfproj</c>
/// (<see cref="ProjectSettings"/>), applies its settings (window, physics, audio, localization, exposure, shadow quality,
/// input map), adds
/// the autoloads and starts the main scene — or <c>--scene</c> — and lets the scene tree run the game. A game's desktop project is one
/// line: <c>return GameHost.Run(args, typeof(MyNode).Assembly);</c>. Command-line flags: <see cref="GameHostOptions"/>.
/// </summary>
/// <remarks>
/// Not sealed: a game that needs the legacy hooks can subclass it (call the base methods). Subclassing
/// <see cref="Engine"/> directly keeps working too (the editor and the render-test host do).
/// </remarks>
public class GameHost : Engine
{
    public GameHost(ProjectSettings settings, GameHostOptions? options = null)
        : this(settings, options, [])
    {
    }

    /// <param name="settings">The project settings.</param>
    /// <param name="options">Command-line options.</param>
    /// <param name="gameAssemblies">The game's assemblies; Debug engine builds hot-reload their source <c>Assets/</c> UI (<see cref="CreateUiOptions"/>).</param>
    public GameHost(ProjectSettings settings, GameHostOptions? options, IReadOnlyList<Assembly> gameAssemblies)
        : this(settings, options, gameAssemblies, null)
    {
    }

    /// <param name="settings">The project settings.</param>
    /// <param name="options">Command-line options (they win over the player's settings).</param>
    /// <param name="gameAssemblies">The game's assemblies; Debug engine builds hot-reload their source <c>Assets/</c> UI (<see cref="CreateUiOptions"/>).</param>
    /// <param name="userSettings">
    /// The player's settings (<see cref="Run"/> loads them): they patch the engine options before the window opens
    /// (<see cref="MainframeEngine.UserSettings.PatchEngineOptions"/>) and the session applies the rest when it starts. Null: the
    /// project's values only.
    /// </param>
    public GameHost(ProjectSettings settings, GameHostOptions? options, IReadOnlyList<Assembly> gameAssemblies, UserSettings? userSettings)
        : base(WithUi(WithAppIcon(WithSteam((options ?? new GameHostOptions()).Apply(WithUserSettings(
            (settings ?? throw new ArgumentNullException(nameof(settings))).ToEngineOptions(), userSettings)), settings, options)),
            CreateUiOptions(settings, gameAssemblies)))
    {
        Settings = settings;
        Project = settings;
        UserSettings = userSettings;
        HostOptions = options ?? new GameHostOptions();
        Session = new GameSession(Tree, settings, HostOptions) { UserSettings = userSettings };
        Session.QuitRequested += code => Quit(code);
        _profileTrace = ProfilerTraceRun.For(HostOptions, settings.Name, hasGpu: true);
    }

    private readonly ProfilerTraceRun? _profileTrace; // --profile-trace

    private int _updates;
    private bool _startPending;
    private SceneLoad? _startLoad;
    private bool _loadingShotRequested;
    private readonly Queue<(string Path, int Frame, Action<int, int, string?>? Done)> _capturePaths = new(); // one per CaptureFrame the host asked for, in order
    private int _nextScreenshotAt; // index into HostOptions.ScreenshotAt
    private InputRun? _inputRun; // --seed, --record-input, --replay-input
    private WatchRun? _watchRun; // --watch-out
    private IHotReload? _assets; // Debug builds
    private IHotReload? _code; // as well
    private IDebugServer? _debug; // --debug-port
    private bool _firstFrameLogged;
    private bool _loadedLogged;

    /// <summary>
    /// The UI options a game runs with: the project's UI scale (<see cref="ProjectSettings.Ui"/>), and with <paramref name="hotReload"/> (Debug engine builds) the UI also watches the
    /// game assemblies' <c>MainframeContentSource</c> folders (their source <c>Assets/</c>), so editing an <c>.rml</c> or
    /// <c>.rcss</c> in the project reloads the running game.
    /// </summary>
    public static UiServerOptions CreateUiOptions(ProjectSettings settings, IReadOnlyList<Assembly> gameAssemblies,
        bool hotReload = UiServerOptions.DefaultHotReload)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(gameAssemblies);
        return new UiServerOptions
        {
            HotReload = hotReload,
            SourceContentDirectories = hotReload ? UiServerOptions.SourceDirectoriesOf([.. gameAssemblies]) : [],
            Scaling = settings.Ui.ToScaling(),
        };
    }

    private static EngineOptions WithUi(EngineOptions options, UiServerOptions ui)
    {
        options.Ui ??= ui;
        return options;
    }

    private static EngineOptions WithUserSettings(EngineOptions options, UserSettings? userSettings) =>
        userSettings?.PatchEngineOptions(options) ?? options;

    private static EngineOptions WithAppIcon(EngineOptions options)
    {
        // macOS has no per-window icons: SDL's window icon replaces the Dock icon, which a bundled game already has from its
        // .icns (Apple's icon grid; window.icon is full-bleed for Windows and Linux). Unbundled runs still get window.icon.
        if (MacAppBundle.HasIcon)
            options.IconPath = null;
        return options;
    }

    private static EngineOptions WithSteam(EngineOptions options, ProjectSettings settings, GameHostOptions? host)
    {
        options.SteamWriteDevAppIdFile = settings.Steam.DevAppIdFile && IsDevelopmentRun(host ?? new GameHostOptions());
        return options;
    }

    /// <summary>
    /// The assembly metadata key the engine's <c>build/MainframeGame.props</c> stamps on game projects: <c>"true"</c> in
    /// demo builds (<c>DEMO</c> defined), <c>"false"</c> otherwise.
    /// </summary>
    public const string DemoMetadataKey = "MainframeDemo";

    /// <summary>
    /// Whether the running game is its demo build (<see cref="ProjectSettings.IsDemo"/> as the game was built — the
    /// runtime counterpart of <c>#if DEMO</c>). False when no project is running.
    /// </summary>
    public static bool IsDemo => Project?.IsDemo == true;

    /// <summary>The AppContext switch every export sets (<c>build/MainframeGame.props</c>, from mf-export's <c>-p:MainframeExport=true</c>).</summary>
    public const string ExportSwitch = "MainframeEngine.Export";

    /// <summary>Whether this is an exported player build rather than a run from source (<see cref="ExportSwitch"/>).</summary>
    public static bool IsExport => AppContext.TryGetSwitch(ExportSwitch, out var on) && on;

    private static readonly Lock PackGate = new();
    private static IDisposable? _exportPack;
    private static bool _exportPackChecked;

    /// <summary>
    /// Mounts the export's <see cref="PackFormat.FileName"/> beside the application (G19, ADR 0239), once per process and
    /// before anything reads content: <c>project.mfproj</c> and <c>Assets/</c> then come from the pack, and loose files
    /// beside it (a preset's <c>loose</c> globs) from the disk. Development builds have no pack and read loose files.
    /// Throws <see cref="InvalidDataException"/> for a damaged pack, which <see cref="Run"/> reports as a failed start.
    /// </summary>
    public static void MountExportPack()
    {
        lock (PackGate)
        {
            if (_exportPackChecked)
                return;
            _exportPack = PackContentSource.MountBeside(ContentPaths.BaseDirectory);
            _exportPackChecked = true;
            if (_exportPack is not null)
                Log.Info($"[GameHost] Content from {PackFormat.FileName}{(PackKeys.HasKey ? " (encrypted)" : "")}.");
        }
    }

    /// <summary>
    /// The demo flag <paramref name="assemblies"/> were built with (<see cref="DemoMetadataKey"/>; the first that has it
    /// wins), or null when none was built with the engine's game build props.
    /// </summary>
    public static bool? BuiltAsDemo(IEnumerable<Assembly?> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (var assembly in assemblies)
        {
            if (assembly is null)
                continue;
            foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (metadata.Key == DemoMetadataKey && bool.TryParse(metadata.Value, out var demo))
                    return demo;
            }
        }

        return null;
    }

    /// <summary>
    /// A development run — started by the editor (<see cref="GameHostOptions.EditorPort"/>) or a Debug build of the game
    /// (its entry assembly is not optimized) — rather than a shipped build: it may write <c>steam_appid.txt</c> and never
    /// relaunches through Steam.
    /// </summary>
    public static bool IsDevelopmentRun(GameHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.EditorPort is not null
               || Assembly.GetEntryAssembly()?.GetCustomAttribute<System.Diagnostics.DebuggableAttribute>()?.IsJITOptimizerDisabled == true;
    }

    public ProjectSettings Settings { get; }

    public GameHostOptions HostOptions { get; }

    /// <summary>The player's settings this host started with (null when constructed without them).</summary>
    public UserSettings? UserSettings { get; }

    /// <summary>The project session (autoloads, scene, editor link).</summary>
    public GameSession Session { get; }

    /// <summary>The running game's project settings (null before <see cref="Run"/> loads them; tools and tests have none).</summary>
    public static ProjectSettings? Project { get; internal set; }

    /// <summary>The game's own command-line arguments: everything after <c>++</c> (<see cref="GameHostOptions.UserArgs"/>).</summary>
    public static IReadOnlyList<string> UserArgs { get; private set; } = [];

    /// <summary>
    /// The game was compiled in Debug (its first assembly passed to <see cref="Run"/> carries a debuggable, unoptimised
    /// JIT setting): for developer keys and checks that must never ship. False before <see cref="Run"/>.
    /// </summary>
    public static bool IsDebugBuild { get; private set; }

    /// <summary>
    /// The running game's writable folder for saves and settings: <see cref="UserDataPaths.GetDirectory"/> of the
    /// project's <see cref="ProjectSettings.UserDataFolderName"/> (the engine's logs live there too), created on first use. <c>MAINFRAME_USER_DATA</c> moves its base
    /// (harness and test runs point it at a scratch folder). Before a project is loaded (tests), the game name is "game".
    /// </summary>
    public static string UserDataDirectory
    {
        get
        {
            var directory = UserDataPaths.GetDirectory(Project?.UserDataFolderName is { Length: > 0 } name ? name : "game");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    /// <summary>A path inside <see cref="UserDataDirectory"/> (<c>"saves/run-1.json"</c>; forward slashes are fine).</summary>
    public static string UserDataPath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return Path.Combine(UserDataDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// Parses <paramref name="args"/>, loads the project (<c>--project</c>, else <c>project.mfproj</c> next to the app),
    /// registers <paramref name="gameAssemblies"/> and <see cref="ProjectSettings.Assemblies"/>, logs to the console and a
    /// rotating file in the user data folder, and runs until the window closes. Returns the process exit code
    /// (<see cref="ExitCode"/>, or the game's own from <see cref="SceneTree.Quit(int)"/>).
    /// </summary>
    public static int Run(string[] args, params Assembly[] gameAssemblies) => Run(args, null, gameAssemblies);

    /// <summary>
    /// <see cref="Run(string[], Assembly[])"/> for a game of systems (docs/engine/project-and-gamehost.md#a-game-of-systems):
    /// <paramref name="setup"/> adds the systems and spawns the first entities. The project needs no main scene.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="setup">Called once, before the first frame.</param>
    /// <param name="gameAssemblies">The game's assemblies, as <c>typeof(GameSystems).Assembly</c>.</param>
    public static int Run(string[] args, Action<GameSetup>? setup, params Assembly[] gameAssemblies)
    {
        ArgumentNullException.ThrowIfNull(args);
        NativeAppBundle.Apply(); // a NativeAOT executable in a macOS bundle: Contents/MonoBundle is its base directory (ADR 0259)
        GameHostOptions options;
        try
        {
            options = GameHostOptions.Parse(args);
            UserArgs = options.UserArgs;
            IsDebugBuild = gameAssemblies.Length > 0 && gameAssemblies[0].GetCustomAttribute<System.Diagnostics.DebuggableAttribute>()?.IsJITOptimizerDisabled == true;
        }
        catch (ArgumentException e)
        {
            Log.Error($"[GameHost] {e.Message}");
            return (int)ExitCode.BadCommandLine;
        }

        if ((options.DebugPort is not null || options.WatchCode) && !DebugLink.IsAvailable)
        {
            Log.Error($"[GameHost] {DebugLink.Missing}");
            return (int)ExitCode.BadCommandLine;
        }

        if (options.MusicPath is not null && (!StudioLink.IsAvailable || options.Headless))
        {
            Log.Error($"[GameHost] {(options.Headless ? "--music has a window: leave out --headless." : StudioLink.Missing)}");
            return (int)ExitCode.BadCommandLine;
        }

        try
        {
            RunSession.Begin(options, args);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[GameHost] The run cannot be reported: {e.Message}");
            return (int)ExitCode.Error;
        }

        var exit = RunProject(args, options, setup, gameAssemblies);
        return RunSession.Current?.End(exit) ?? exit;
    }

    private static int RunProject(string[] args, GameHostOptions options, Action<GameSetup>? setup, Assembly[] gameAssemblies)
    {
        ProjectSettings settings;
        try
        {
            // An export's pack key is registered by the game assemblies' generated module initializers (G19 phase 3),
            // which `typeof(X).Assembly` alone does not run.
            foreach (var assembly in gameAssemblies)
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            if (Assembly.GetEntryAssembly() is { } entry)
                System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(entry.ManifestModule.ModuleHandle);
            MountExportPack();
            settings = options.ProjectPath is { } path
                ? ProjectSettings.Load(path)
                : ProjectSettings.LoadFromApplicationDirectory()
                  ?? throw new FileNotFoundException($"No {ProjectSettings.FileName} next to the application ({ContentPaths.BaseDirectory}); pass --project <path>.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"[GameHost] {e.Message}");
            return (int)ExitCode.Error;
        }

        try
        {
            options = options.WithInputReplay(); // --replay-input: the file's fps, seed and scene
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"[GameHost] --replay-input {options.ReplayInputPath}: {e.Message}");
            return (int)ExitCode.Error;
        }

        // The build decides demo or full game (-p:MainframeDemo may differ from the project file it copied).
        if (BuiltAsDemo([Assembly.GetEntryAssembly(), .. gameAssemblies]) is { } demo)
            settings.IsDemo = demo;
        if (settings.IsDemo)
            Log.Info($"[GameHost] Demo build (Steam app {settings.SteamAppId}).");
        if (settings.Steam.RestartThroughSteam && !IsDevelopmentRun(options) && Steam.RestartAppIfNecessary(settings.SteamAppId))
        {
            Log.Info($"[GameHost] Not started by Steam: relaunching through Steam (app {settings.SteamAppId}).");
            return (int)ExitCode.Ok;
        }

        // G15 (ADR 0221): native dumps need the runtime's variables before it starts; a shipped desktop game that asks
        // for them runs as its own supervised child (before the file log, which the child owns).
        if (CrashSupervisor.ShouldSupervise(settings, options))
        {
            RunSession.Current?.Abandon(); // the child reports its run
            if (CrashSupervisor.Run(args, settings) is { } childExit)
                return childExit;
            RunSession.Begin(options, args);
        }

        var fileLog = options.LogFile ? TryCreateFileLog(settings.UserDataFolderName) : null;
        if (fileLog is not null)
            Log.AddSink(fileLog);
        InstallCrashReporter(settings, fileLog, options.Headless);
        RunSession.Current?.WatchThreads();
        if (options.Headless)
            return RunHeadless(settings, options, setup, gameAssemblies, fileLog);

        // The player's settings.json, before the window exists: VSync, the windowed size and the language patch the engine
        // options; the session applies the rest when it starts (after the file log, so a damaged file is reported there).
        var userSettings = UserSettings.Current = UserSettings.Load(settings);
        CrashReporter.UploadConsent = userSettings.CrashUploadConsent;

        GameHost? host = null;
        var exit = (int)ExitCode.Error;
        Exception? failure = null;
        try
        {
            GameSession.LoadGameAssemblies(settings, gameAssemblies);
            host = new GameHost(settings, options, gameAssemblies, userSettings);
            host.Session.Setup = setup;
            exit = (int)host.Run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The report first: shutting down after a lost device can throw again and must not hide this.
            failure = e;
            exit = (int)ExitCode.Crashed;
            ReportFatal(e);
        }
        finally
        {
            // OnClose shuts the session down on a normal exit; after a crash the editor still gets its goodbye. Each step
            // is guarded: a second exception is logged, never thrown over the first.
            ShutdownStep(host, static h => h.Session.Shutdown(ExitCode.Error), ref failure, ref exit);
            ShutdownStep(host, static h => h.Dispose(), ref failure, ref exit);
            EndCrashReporting(fileLog);
        }

        return exit;
    }

    // The fatal path's order: the report (bundle, editor link), then the log line, then shutdown.
    private static void ReportFatal(Exception exception)
    {
        CrashReporter.WriteReport(exception, CrashKind.ManagedException);
        RunSession.Current?.Crashed(exception);
        Log.Fatal(exception);
    }

    private static void ShutdownStep<T>(T? target, Action<T> step, ref Exception? failure, ref int exit)
        where T : class
    {
        if (target is null)
            return;
        try
        {
            step(target);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (failure is null)
            {
                failure = e;
                exit = (int)ExitCode.Crashed;
                ReportFatal(e);
            }
            else
            {
                Log.Error($"[GameHost] Shutting down after the error failed too ({e.GetType().Name}: {e.Message}); the first error was reported.");
            }
        }
    }

    // G15: the crash reporter of a game run, after the file log so its tail and flush are this run's.
    private static void InstallCrashReporter(ProjectSettings settings, FileLogSink? fileLog, bool headless)
    {
        if (!settings.Crash.Enabled)
            return;
        try
        {
            CrashReporter.Install(CrashReporterOptions.ForProject(settings, fileLog, headless, IsDebugBuild));
            CrashReporter.Uploader = HttpCrashUploader.FromProject(settings.Crash);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning($"[Crash] Crash reporting is off: {e.Message}");
        }
    }

    // A clean end of the run: the sentinel goes (no unclean-exit report next time), then the file log.
    private static void EndCrashReporting(FileLogSink? fileLog)
    {
        if (CrashReporter.Uploader is IDisposable uploader)
            uploader.Dispose();
        CrashReporter.Shutdown();
        CrashContext.Gpu = null;
        if (fileLog is not null)
        {
            Log.RemoveSink(fileLog);
            fileLog.Dispose();
        }
    }

    /// <summary>Whether the running game is headless (<c>--headless</c>: <see cref="HeadlessHost"/>; Godot's "headless" display server).</summary>
    public static bool IsHeadless { get; private set; }

    private static int RunHeadless(ProjectSettings settings, GameHostOptions options, Action<GameSetup>? setup, Assembly[] gameAssemblies, FileLogSink? fileLog)
    {
        IsHeadless = true;
        HeadlessHost? host = null;
        var exit = (int)ExitCode.Error;
        Exception? failure = null;
        try
        {
            GameSession.LoadGameAssemblies(settings, gameAssemblies);
            host = new HeadlessHost(settings, options);
            CrashReporter.UploadConsent = host.UserSettings.CrashUploadConsent;
            host.Session.Setup = setup;
            exit = (int)host.Run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            failure = e;
            exit = (int)ExitCode.Crashed;
            ReportFatal(e);
        }
        finally
        {
            // After a crash the editor's goodbye carries the error (Dispose would report the host's own exit code).
            if (failure is not null)
                ShutdownStep(host, static h => h.Session.Shutdown(ExitCode.Error), ref failure, ref exit);
            ShutdownStep(host, static h => h.Dispose(), ref failure, ref exit);
            IsHeadless = false;
            EndCrashReporting(fileLog);
        }

        return exit;
    }

    /// <summary>
    /// The save server a project runs with: <see cref="LocalSaveStorage"/> in <c>{user data}/saves</c> (created by the first
    /// save, not here) and the project's <c>saves</c> section. <see cref="GameHost"/> and <see cref="HeadlessHost"/> register it.
    /// </summary>
    public static SaveServer CreateSaveServer(ProjectSettings settings, SceneTree? tree)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var folder = Path.Combine(UserDataPaths.GetDirectory(settings.UserDataFolderName), "saves");
        return new SaveServer(new LocalSaveStorage(folder), SaveOptions.FromProject(settings), tree);
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        // Registered last, so it is disposed first on close: queued saves are flushed while everything else still runs.
        Servers.Register(CreateSaveServer(Settings, Tree));
        if (Servers.Get<NavigationServer2D>() is { } navigation)
            Settings.Navigation.ApplyTo(navigation); // G3.10
        Settings.Jobs.Apply(); // #242
        RunSession.Current?.Attach(Tree, Settings.Name, (Renderer as IVulkanContext)?.Validation, Renderer.Gpu);
        if (Settings.Window.MaxFps > 0)
            MaxFPS = Settings.Window.MaxFps;
        if (Renderer is IVulkanContext vk)
        {
            vk.Exposure = Settings.Rendering.Exposure;
            vk.AntiAliasing = Settings.Rendering.AntiAliasing;
            vk.TaaSharpness = Settings.Rendering.TaaSharpness;
            vk.TaaSupersampledHistory = Settings.Rendering.TaaSupersampledHistory; // before TAA first runs (ADR 0304)
            vk.Scaling3DMode = Settings.Rendering.Scaling3DMode; // ADR 0174
            vk.Scaling3DScale = Settings.Rendering.Scaling3DScale;
            vk.FsrSharpness = Settings.Rendering.FsrSharpness;
        }
        PipelinedFrames |= Settings.Rendering.PipelinedFrames; // ADR 0437
        if (Servers.Render is { } render)
        {
            render.ShadowQuality = Settings.Rendering.Shadows; // before any visual creates GPU resources (Off)
            render.WaterSsr = Settings.Rendering.WaterSsr;
            render.WaterSsrMaxDistance = Settings.Rendering.WaterSsrMaxDistance; // ADR 0299
            render.VolumetricFogQuality = Settings.Rendering.VolumetricFogQuality; // G8e.3
            render.CloudQuality = Settings.Rendering.CloudQuality; // ADR 0297
            render.MeshLodThreshold = Settings.Rendering.MeshLodThreshold; // G6.4
            render.TextureStreaming = Settings.Rendering.TextureStreaming; // ADR 0302
            render.TextureBudgetMB = Settings.Rendering.TextureBudgetMB;
        }
        // The session (autoloads, the main scene) starts on the first update, once the window is up (Godot readies the
        // scene after its window exists): SDL shows the window after OnLoad, which took ~0.3 s that the first scene's
        // first frame would otherwise lose (process deltas drop what the physics steps cannot cover).
        _startPending = true;
        try
        {
            _inputRun = InputRun.For(HostOptions, Settings, Tree); // seeds GameRandom before the first scene
            _watchRun = WatchRun.For(HostOptions, Settings, Tree, CrashContext.Gpu?.Name ?? "");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"[Input] {e.Message}");
            Quit(ExitCode.Error);
        }

        _assets = DebugLink.Watch(Tree);
        _code = DebugLink.ReloadCode(Tree, this, HostOptions.WatchCode);
        _debug = DebugLink.Open(new DebugTarget(Tree, Settings, HostOptions, code => Quit(code), CaptureForDebugLink, _assets, _code));

        CreateRecorder();
        SetCrashContext();
    }

    // G15: what a crash report reads at crash time (never per frame).
    private void SetCrashContext()
    {
        CrashContext.Scene = () => Tree.CurrentScenePath;
        CrashContext.RenderedFrames = () => RenderedFrameCount;
        CrashContext.ProcessFrames = () => (long)Tree.ProcessFrames;
        CrashContext.Settings = () => CrashSettingsSnapshot(Settings, Renderer as IVulkanContext, UserSettings);
    }

    /// <summary>
    /// A report's <c>settings.json</c>: the effective <c>project.mfproj</c> (after the demo override; <c>crash.upload</c>
    /// left out), the live render state and the player's <c>settings.json</c>.
    /// </summary>
    internal static byte[] CrashSettingsSnapshot(ProjectSettings settings, IVulkanContext? vulkan, UserSettings? user)
    {
        var root = new System.Text.Json.Nodes.JsonObject();
        if (System.Text.Json.Nodes.JsonNode.Parse(settings.ToJson()) is System.Text.Json.Nodes.JsonObject project)
        {
            if (project["crash"] is System.Text.Json.Nodes.JsonObject crash)
                crash.Remove("upload"); // the endpoint (a DSN's key) is the developer's, not part of a report
            project["isDemo"] = settings.IsDemo;
            root["project"] = project;
        }

        if (vulkan is not null)
        {
            root["render"] = new System.Text.Json.Nodes.JsonObject
            {
                ["antiAliasing"] = vulkan.AntiAliasing.ToString(),
                ["scaling3DMode"] = vulkan.Scaling3DMode.ToString(),
                ["scaling3DScale"] = vulkan.Scaling3DScale,
                ["exposure"] = vulkan.Exposure,
                ["vsync"] = (vulkan as IRenderer)?.VSync,
                ["extent"] = $"{vulkan.SwapchainExtent.Width}x{vulkan.SwapchainExtent.Height}",
            };
        }

        if (user is not null && System.Text.Json.Nodes.JsonNode.Parse(user.Config.ToJson()) is { } player)
            root["user"] = player;
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    // G15: once the first scene is on screen, the player's prompt for an earlier run's report (or, with their consent,
    // the upload). Never in automated runs (--max-frames, --screenshot, --hidden, offline recording).
    private void OfferCrashReports()
    {
        if (!CrashReporter.IsInstalled || !Settings.Crash.Enabled)
            return;
        var pending = CrashReporter.PendingReports;
        if (pending.Count == 0)
            return;
        if (CrashReporter.Uploader is { } uploader && Settings.Crash.Upload.Mode == CrashUploadMode.Consented && CrashReporter.UploadConsent)
        {
            Log.Info($"[Crash] Sending {pending.Count} report(s) from earlier runs (the player agreed).");
            _ = Task.Run(async () =>
            {
                foreach (var report in pending)
                {
                    var result = await uploader.SendAsync(report).ConfigureAwait(false);
                    if (result.Success)
                        CrashReporter.MarkHandled(report, CrashDisposition.Sent);
                    else
                        Log.Warning($"[Crash] Sending {report.Folder} failed: {result.Error}");
                }
            });
            return;
        }

        if (Settings.Crash.Prompt != CrashPromptMode.Ask || Ui is null || HostOptions.MaxFrames > 0 || HostOptions.Hidden ||
            HostOptions.ScreenshotPath is not null || HostOptions.RecordOffline)
            return;
        if (!IsExport)
        {
            // A run from source: a developer stopping it from the terminal or the debugger is not a player's crash.
            Log.Info($"[Crash] {pending.Count} report(s) from earlier runs in {Path.GetDirectoryName(pending[0].Folder)} (the prompt shows only in exports).");
            return;
        }
        CrashPrompt.Show(Tree, new CrashPromptOptions { GameName = Settings.Name, Settings = UserSettings }, pending);
    }

    // Gameplay recording (ADR 0190): the renderer streams frames and the audio server exists from here on. --record
    // starts it on the first update, just before the session, so the start scene's loading is recorded too.
    private void CreateRecorder()
    {
        var recorder = Tree.Recorder = new GameRecorder(
            _ => new FfmpegRecordingBackend(FfmpegResolver.ResolveForThisMachine(HostOptions.FfmpegPath)),
            Renderer as IFrameStreamSource,
            Servers.Get<AudioServer>(),
            HostOptions.RecordOffline ? HostOptions.FixedFps : 0,
            new CaptureInfoSource(Settings.Name, () => Tree.CurrentScenePath ?? "", EngineInfo.Version));
        Session.AttachRecorder(recorder);
        recorder.Started += () => DevOverlayVisible = false; // F12 still brings it back, into the recording
        if (HostOptions.RecordPath is not null)
        {
            // Stopped also fires from OnClose (the normal end at quit), where Quit only sets the exit code Run returns.
            recorder.Stopped += result =>
            {
                if (ShouldQuitOnRecordingError(HostOptions.RecordOffline, result))
                {
                    Log.Error("[Recorder] The offline --record run did not produce a recording: exiting with an error.");
                    Quit(ExitCode.Error);
                }
            };
        }
        // A key released in another window never sends its key-up here: the recorder must not think it is still held.
        Window.FocusChanged += focused =>
        {
            if (!focused)
                recorder.ReleaseHeldInput();
        };
    }

    /// <summary>Whether the game asks for focus as it starts: an interactive run (not <c>--hidden</c>, no <c>--max-frames</c>) whose window does not have it.</summary>
    internal static bool ShouldGrabFocusAtStart(GameHostOptions options, bool focused) =>
        !focused && !options.Hidden && options.MaxFrames == 0;

    /// <summary>
    /// Whether a <c>--record</c> run that ended with <paramref name="result"/> must exit non-zero: only an offline run
    /// (a capture script or CI job whose whole purpose is the file) whose recording ended with an error, or whose
    /// finalising did not finish before shutdown gave up on it (<paramref name="result"/> null). A live run plays on, so
    /// the player keeps their game and only sees the logged error.
    /// </summary>
    internal static bool ShouldQuitOnRecordingError(bool offline, RecordingResult? result) =>
        offline && (result is null || result.Error is not null);

    // --record: a run that cannot record fails loudly instead of playing unrecorded. False when the game must quit.
    private bool StartCommandLineRecording()
    {
        if (HostOptions.RecordPath is not { } path || Tree.Recorder is not { } recorder)
            return true;
        try
        {
            recorder.Start(new RecordingOptions { Path = path, Fps = HostOptions.FixedFps > 0 ? HostOptions.FixedFps : 60 });
            return true;
        }
        catch (Exception e) when (e is FfmpegNotFoundException or IOException or InvalidOperationException or UnauthorizedAccessException
                                      or ArgumentException)
        {
            Log.Error($"[Recorder] {e.Message}");
            Session.ReportRecordingFailed(path, e.Message); // the editor's Play and Record shows "Recording failed" with why
            return false;
        }
    }

    /// <summary>
    /// Whether the start scene loads asynchronously behind a loading screen (ADR 0183): the project's <c>loading.async</c>
    /// unless <c>--sync-load</c>.
    /// </summary>
    public bool LoadsAsync => Settings.Loading.Async && !HostOptions.SyncLoad;

    /// <summary>The start scene's asynchronous load (null when loading synchronously, before the start or without a scene).</summary>
    public SceneLoad? StartLoad => _startLoad;

    /// <summary>The loading screen shown for the start scene (null once it has faded out, or when there is none).</summary>
    public LoadingScreen? LoadingScreen { get; private set; }

    // What the game does by itself only counts frames; the rest asks for what the last one came to, or changes what is drawn.
    private protected override bool HostUpdateReadsFrame =>
        _startPending || !_loadedLogged || Tree.IsLoading || _debug is not null || _profileTrace is not null || _watchRun is not null
        || HostOptions.MusicPath is not null || HostOptions.BakeLighting;

    private protected override void OnHostUpdate(in GameTime gameTime)
    {
        if (_startPending)
        {
            _startPending = false;
            DiscardFrameDelta();
            // #314: a game started from a shell that is not in front opens behind it; ask to come forward once (not for
            // hidden or frame-limited runs, which are automation and must not steal focus).
            if (ShouldGrabFocusAtStart(HostOptions, Tree.Input.IsWindowFocused))
                Tree.Window?.GrabFocus();
            if (!StartCommandLineRecording())
            {
                Quit(ExitCode.Error);
                return;
            }

            if (LoadsAsync)
            {
                StartAsync();
            }
            else
            {
                // The synchronous load blocks this update: open a loading span now, the recorder's update below closes
                // it. Today the first captured frame comes after this load, and the live origin is anchored there, so
                // the load is not in the video and the span is empty (dropped); it is marked anyway so a recording
                // that already has frames when a synchronous start load runs never shows the hitch as play.
                Tree.Recorder?.OnUpdate(loading: true, paused: false);
                if (!Session.Start())
                {
                    Quit(ExitCode.Error);
                    return;
                }
            }
        }

        if (HostOptions.MusicPath is { } song)
            UpdateMusic(song);
        LogStartTimes();
        if (_profileTrace?.Update(Tree.IsLoading) == true)
        {
            Quit(ExitCode.Ok); // --profile-frames: the trace is written
            return;
        }

        Session.Update(gameTime);
        Tree.Recorder?.OnUpdate(Tree.IsLoading, Tree.Paused); // before the early return: loading frames are recorded too
        if (RunSession.Current?.Update(Tree.IsLoading) is { } ended)
        {
            if (CurrentExitCode == ExitCode.Ok) // a failed start keeps its own code
                Quit(ended); // --fail-on, --timeout
            return;
        }

        _assets?.Update(gameTime.DeltaTime);
        _code?.Update(gameTime.DeltaTime);
        _debug?.Update();
        if (Tree.IsLoading)
        {
            // --loading-screenshot: the loading screen at half progress (or its last frame, if the load skips past it).
            if (HostOptions.LoadingScreenshotPath is { } loadingShot && !_loadingShotRequested && _startLoad is { } load &&
                (load.Progress >= 0.5f || load.IsCompleted))
            {
                _loadingShotRequested = true;
                _capturePaths.Enqueue((loadingShot, 0, null));
                CaptureFrame();
            }

            return; // frames count once the game is on screen
        }

        if (Tree.StandsStill && HostOptions.MusicPath is null)
            return; // held by the debug link: this frame is not one of the game. Under --music there is only Studio, and the frames are its

        if (_inputRun?.Update() == true) // before the tree's tick: the replay's events for the step about to run
        {
            Quit(ExitCode.Ok); // --state-out is written
            return;
        }

        _debug?.BeforeStep();
        _watchRun?.Update();
        _updates++;
        var capture = false;
        if (HostOptions.ScreenshotPath is { } screenshot && _updates == HostOptions.ScreenshotFrame)
        {
            _capturePaths.Enqueue((screenshot, _updates, null));
            capture = true;
        }

        var at = HostOptions.ScreenshotAt;
        if (_nextScreenshotAt < at.Count && at[_nextScreenshotAt] == _updates)
        {
            _capturePaths.Enqueue((HostOptions.ScreenshotAtPath(at[_nextScreenshotAt++]), _updates, null));
            capture = true;
        }

        if (!capture)
            return;
        RunSession.Current?.SkipAllocations();
        CaptureFrame();
    }

    // --music: there is no game behind Studio to go back to.
    private bool _isMusicOpen; // since it was

    private void UpdateMusic(string song)
    {
        if (!_isMusicOpen)
        {
            _isMusicOpen = true; // the debug link may have made Studio already, for its methods
            OpenStudio(song, HostOptions.MusicView);
        }
        else if (Tree.Studio is not { IsOpen: true })
            Tree.Quit(); // not before the song is saved, or is not to be
    }

    private void CaptureForDebugLink(string path, Action<int, int, string?> done)
    {
        _capturePaths.Enqueue((path, _updates, done));
        CaptureFrame();
    }

    private void StartAsync()
    {
        var load = _startLoad = Session.StartAsync(new SceneLoadOptions { HoldSeconds = HostOptions.LoadingHoldSeconds });
        if (load is null)
            return;

        load.Completed += l =>
        {
            if (l.Stage == SceneLoadStage.Failed)
                Quit(ExitCode.Error);
        };
        var source = Settings.Loading.Screen ?? MainframeEngine.LoadingScreen.DefaultSource;
        if (Ui is not null && source.Length > 0)
        {
            LoadingScreen = MainframeEngine.LoadingScreen.Show(Tree, load, source, Settings.Name);
            LoadingScreen.Closed += () => LoadingScreen = null;
        }
    }

    // How long the window took to show something and the game to be playable, from the process start (ADR 0183).
    private void LogStartTimes()
    {
        if (!_firstFrameLogged && RenderedFrameCount > 0)
        {
            _firstFrameLogged = true;
            Log.Info($"[GameHost] First frame presented {SinceProcessStart():0} ms after the process started.");
        }

        if (!_loadedLogged && RenderedFrameCount > 0 && !Tree.IsLoading && (_startLoad is null || _startLoad.IsCompleted))
        {
            _loadedLogged = true;
            Log.Info($"[GameHost] Start scene on screen {SinceProcessStart():0} ms after the process started" +
                     (_startLoad is { } load ? $" (loaded asynchronously in {load.Elapsed.TotalSeconds:0.00} s)." : "."));
            OfferCrashReports(); // after the loading screen (ADR 0183)
        }
    }

    private static double SinceProcessStart()
    {
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            return (DateTime.Now - process.StartTime).TotalMilliseconds;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return double.NaN;
        }
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        // One capture can answer two requests of the same update (--screenshot and --screenshot-at on one frame).
        while (_capturePaths.TryDequeue(out var shot))
        {
            var path = shot.Path;
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
                    Directory.CreateDirectory(directory);
                capture.SavePng(path);
                RunSession.Current?.AddScreenshot(path, shot.Frame);
                Log.Info($"[GameHost] Screenshot saved to {Path.GetFullPath(path)} ({capture.Width}x{capture.Height}).");
                shot.Done?.Invoke(capture.Width, capture.Height, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[GameHost] Could not save the screenshot '{path}': {e.Message}");
                shot.Done?.Invoke(0, 0, e.Message);
            }
        }
    }

    protected override void OnClose()
    {
        // The renderer (pending frames) and the audio server (the tap) must still be alive while the recording stops.
        if (Tree.Recorder is { } recorder)
        {
            if (recorder.IsRecording || recorder.IsFinalising)
            {
                // A result (success or error) raised Stopped, whose handler already set the exit code.
                if (recorder.StopAndWait(TimeSpan.FromMinutes(2)) is null)
                {
                    Log.Error("[Recorder] Finalising the recording took over two minutes; the partial files were kept.");
                    if (ShouldQuitOnRecordingError(HostOptions.RecordOffline, null))
                    {
                        Log.Error("[Recorder] The offline --record run did not produce a recording: exiting with an error.");
                        Quit(ExitCode.Error); // only sets the code Run returns: the window is already closing
                    }
                }
            }
            else
            {
                recorder.PollCompletion(); // finished since the last update: still raise Stopped and log the result
            }
        }

        _debug?.Dispose();
        _code?.Dispose();
        _assets?.Dispose();
        _profileTrace?.Exit();
        RunSession.Current?.Collect(); // while the tree and the renderer live
        _inputRun?.Dispose();
        _watchRun?.Dispose();
        Session.Shutdown(CurrentExitCode);
        base.OnClose();
    }

    private static FileLogSink? TryCreateFileLog(string gameName)
    {
        try
        {
            return FileLogSink.ForUser(gameName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[GameHost] No log file: {e.Message}");
            return null;
        }
    }
}
