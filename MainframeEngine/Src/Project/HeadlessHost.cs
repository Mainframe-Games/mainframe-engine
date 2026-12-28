using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// <see cref="GameHost"/>'s <c>--headless</c> run (Godot's <c>--headless</c>): the project's scene tree with no window,
/// renderer, canvas, UI or audio device, for dedicated servers. Registers networking (<see cref="Networking.MultiplayerApi"/>),
/// the physics servers, an audio server on the null device (buses and players still work, nothing is heard) and a
/// <see cref="SaveServer"/> (no thumbnails), runs <see cref="GameSession"/> (input map, autoloads, the main scene) and ticks the tree at the project's
/// <c>maxFps</c>, else the physics rate. The root viewport has the project's window size, as in Godot. Canvas items still run their draws (Godot calls <c>_draw</c> headless too);
/// nothing renders them. Ctrl+C or SIGTERM is a close request (the game may save), then a quit.
/// </summary>
public sealed class HeadlessHost : IDisposable
{
    private readonly EngineOptions _options;
    private readonly FPSCounter _fps = new();
    private readonly System.Numerics.Vector2 _size;
    private PosixSignalRegistration? _sigterm;
    private volatile bool _closeSignalled;
    private bool _quit;
    private ExitCode _exitCode = ExitCode.Ok;
    private bool _disposed;

    public HeadlessHost(ProjectSettings settings, GameHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        options ??= new GameHostOptions();
        _options = options.Apply(settings.ToEngineOptions());
        Profiler.Configure(_options.Profiler ?? new ProfilerOptions()); // G10: CPU lanes only (no renderer)
        Profiler.SetMainThread();
        EngineCounters.EnsureRegistered();
        Localization.Tr.Configure(_options.Localization ?? new Localization.LocalizationOptions(), _options.Locale);
        Tree = new SceneTree { PhysicsTicksPerSecond = _options.PhysicsTicksPerSecond, TimeScale = _options.TimeScale, LoadsCellsHere = _options.LoadsCellsHere };
        Input.Current = Tree.Input;
        Tree.QuitRequested += code => Quit((ExitCode)code);
        GameHost.Project = settings;
        // The player's settings.json for the game's own sections (Config) only: there is no window, audio device or input to apply them to.
        UserSettings = UserSettings.Current = UserSettings.Load(settings);

        // Disposed in reverse order after the tree is freed, like Engine.OnLoad's servers.
        Networking.MultiplayerApi.Attach(Tree);
        if (_options.Audio.Enabled)
        {
            var audio = _options.Audio;
            audio.Device = AudioDeviceMode.Null;
            try
            {
                Tree.Servers.Register(AudioServer.Create(audio, Tree));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Error($"[Audio] Audio is unavailable: {e}");
            }
        }

        Tree.Servers.Register(new PhysicsServer3D(_options.Physics3D));
        Tree.Servers.Register(new PhysicsServer2D(_options.Physics2D));
        var navigation = new NavigationServer2D(); // G3a: dedicated servers are where agents run
        settings.Navigation.ApplyTo(navigation);
        Tree.Servers.Register(navigation);
        settings.Jobs.Apply();
        Tree.Servers.Register(new NavigationServer3D()); // G3.11
        Tree.Servers.Register(GameHost.CreateSaveServer(settings, Tree)); // last: disposed (flushed) first

        Session = new GameSession(Tree, settings, options);
        Session.QuitRequested += Quit;
        RunSession.Current?.Attach(Tree, settings.Name, null);
        try
        {
            _inputRun = InputRun.For(options, settings, Tree); // --seed, --replay-input (no devices to record headless)
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"[Input] {e.Message}");
            Quit(ExitCode.Error);
        }

        // Godot keeps the project's window size headless: projection, GetVisibleRect and stretch behave as in a window.
        _size = new System.Numerics.Vector2(Math.Max(1, settings.Window.Width), Math.Max(1, settings.Window.Height));
        Tree.Root.SetSize(_size);
        FrameRate = settings.Window.MaxFps > 0 ? settings.Window.MaxFps : _options.PhysicsTicksPerSecond;

        // G15: read only at crash time. No prompt headless: earlier reports are logged for the server's operator.
        CrashContext.Scene = () => Tree.CurrentScenePath;
        CrashContext.ProcessFrames = () => (long)Tree.ProcessFrames;
        CrashContext.Settings = () => GameHost.CrashSettingsSnapshot(settings, null, UserSettings);
        if (CrashReporter.IsInstalled && CrashReporter.PendingReports is { Count: > 0 } pending)
            Log.Warning($"[Crash] {pending.Count} crash report(s) from earlier runs in {CrashReporter.Directory} (newest: {pending[0].Summary}).");

        if (_options.Profiler?.RecordFromStart == true)
            _profilerToken = Profiler.Acquire();
        _profileTrace = ProfilerTraceRun.For(options, settings.Name, hasGpu: false);
        _assets = DebugLink.Watch(Tree);
        _code = DebugLink.ReloadCode(Tree, this, options.WatchCode);
        _debug = DebugLink.Open(new DebugTarget(Tree, settings, options, Quit, Capture: null, _assets, _code));
    }

    private readonly InputRun? _inputRun;
    private readonly IHotReload? _assets; // Debug builds
    private readonly IHotReload? _code; // as well
    private readonly IDebugServer? _debug; // --debug-port
    private int _profilerToken;
    private readonly ProfilerTraceRun? _profileTrace;

    /// <summary>The tree the game runs in.</summary>
    public SceneTree Tree { get; }

    /// <summary>The project session (autoloads, scene, editor link).</summary>
    public GameSession Session { get; }

    /// <summary>The player's settings file, loaded for <see cref="MainframeEngine.UserSettings.Config"/> (never applied headless).</summary>
    public UserSettings UserSettings { get; }

    /// <summary>Updates per second the loop is held to.</summary>
    public int FrameRate { get; }

    /// <summary>Updates run so far.</summary>
    public uint Frames { get; private set; }

    /// <summary>Starts the session and runs until <see cref="Quit"/> (or <c>--max-frames</c>); returns the exit code.</summary>
    public ExitCode Run()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Log.Info($"[GameHost] Headless: no window, renderer or audio device; {FrameRate} updates/s.");
        Console.CancelKeyPress += OnCancelKeyPress;
        if (!OperatingSystem.IsWindows())
            _sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSigterm);
        try
        {
            if (_quit || !Session.Start())
                return ExitCode.Error;
            var period = Stopwatch.Frequency / (double)Math.Max(1, FrameRate);
            var last = Stopwatch.GetTimestamp();
            var next = last + (long)period;
            while (!_quit)
            {
                if (_closeSignalled)
                {
                    _closeSignalled = false;
                    Tree.NotifyCloseRequested();
                    Quit(ExitCode.Ok);
                }

                var now = Stopwatch.GetTimestamp();
                Step((float)((now - last) / (double)Stopwatch.Frequency));
                last = now;
                if (_options.MaxFrames > 0 && Frames >= _options.MaxFrames)
                    break;
                Wait(ref next, period);
            }

            return _exitCode;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
            _sigterm?.Dispose();
            _sigterm = null;
        }
    }

    /// <summary>One update of <paramref name="delta"/> seconds (the fixed delta with <c>--fixed-fps</c>): the session, the tree, the draws.</summary>
    public void Step(double delta)
    {
        Profiler.BeginFrame();
        try
        {
            StepFrame(delta);
            if (Profiler.IsFrameRecording)
                EngineCounters.Sample(Tree, null, ref _counterState);
        }
        finally
        {
            Profiler.EndFrame(float.NaN, 0f);
        }
    }

    private EngineCounters.State _counterState;

    private void StepFrame(double delta)
    {
        using var updateScope = EngineMarkers.Update.Auto();
        _fps.Update();
        var time = new GameTime
        {
            DeltaTime = _options.FixedDeltaTime > 0f ? _options.FixedDeltaTime : delta,
            FrameCount = _fps.TotalFrameCount,
            FramesPerSecond = _fps.Fps,
            FramesTimeMs = _fps.Ms,
        };
        if (_profileTrace?.Update(Tree.IsLoading) == true)
        {
            Quit(ExitCode.Ok); // --profile-frames: the trace is written
            return;
        }

        Session.Update(time);
        if (RunSession.Current?.Update(Tree.IsLoading) is { } ended)
        {
            Quit(ended); // --fail-on, --timeout
            return;
        }

        _assets?.Update(time.DeltaTime);
        _code?.Update(time.DeltaTime);
        _debug?.Update();
        if (!Tree.IsLoading && !Tree.StandsStill)
        {
            if (_inputRun?.Update() == true) // before the tick: the replay's events for the step about to run
            {
                Quit(ExitCode.Ok); // --state-out is written
                return;
            }

            _debug?.BeforeStep();
        }

        Tree.Root.SetSize(_size); // recomputes the content scale once the session has applied the project's stretch
        time.DeltaTime = Tree.HeldDelta(time.DeltaTime);
        Tree.AdvanceShaderTime(time.DeltaTime); // as Engine: servers and clients query the same waves
        Tree.Tick(time);
        Frames++;
    }

    /// <summary>Stops the loop after the current update with <paramref name="exitCode"/>.</summary>
    public void Quit(ExitCode exitCode)
    {
        _exitCode = exitCode;
        _quit = true;
    }

    private static void Wait(ref long next, double period)
    {
        var now = Stopwatch.GetTimestamp();
        if (now >= next)
        {
            next = now + (long)period; // behind (a long update): do not try to catch up
            return;
        }

        var ms = (next - now) * 1000.0 / Stopwatch.Frequency;
        if (ms >= 1.0)
            Thread.Sleep(TimeSpan.FromMilliseconds(ms));
        next += (long)period;
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true; // a second Ctrl+C while closing still lands here: the loop ends after its update
        _closeSignalled = true;
    }

    private void OnSigterm(PosixSignalContext context)
    {
        context.Cancel = true;
        _closeSignalled = true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _debug?.Dispose();
        _code?.Dispose();
        _assets?.Dispose();
        _profileTrace?.Exit();
        RunSession.Current?.Collect(); // while the tree lives
        _inputRun?.Dispose();
        Profiler.Release(_profilerToken);
        Session.Shutdown(_exitCode);
        Jobs.CompleteAll(); // no job outlives what it reads
        Tree.Shutdown();
        Tree.Servers.Dispose();
        ResourceLoader.ClearCache();
        if (ReferenceEquals(Input.Current, Tree.Input))
            Input.Current = null;
        if (ReferenceEquals(GameHost.Project, Session.Settings))
            GameHost.Project = null;
    }
}
