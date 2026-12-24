using System.Globalization;
using System.Reflection;
using MainframeEngine.Ecs;
using MainframeEngine.EditorLink;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// What <see cref="GameHost"/> does with a project, on any <see cref="SceneTree"/> (so it runs headless in tests):
/// registers the game assemblies' types, installs the input map, adds the autoloads, starts the main (or
/// <c>--scene</c>) scene, and — with <c>--editor-port</c> — talks to the editor: streams the log, reports status and
/// applies its commands (stop, pause/resume, reload scene) from the game loop. The editor link connects in the
/// constructor (in the background), so start-up logging already reaches the editor.
/// </summary>
public sealed class GameSession : IDisposable
{
    /// <summary>How often status is reported to the editor (also sent on every change).</summary>
    public const float StatusInterval = 0.5f;

    private readonly List<Node> _autoloads = [];
    private readonly List<PackedScene> _autoloadScenes = [];
    private EditorLinkLogSink? _linkSink;
    private EditorLinkCrashSink? _crashSink;
    private float _sinceStatus;
    private float _framesPerSecond;
    private GameRunState _reportedState = GameRunState.Starting;
    private bool _disposed;
    private GameRecorder? _recorder;
    private bool _mustReportRecording;
    private ProfilerStreamer? _profiler; // G10: frames to the editor's Profiler tab while it records
    private MusicLink? _music; // protocol 6: adaptive music commands and reports

    /// <summary>How long <see cref="Shutdown"/> waits for the link to connect when a recording failure is still unsent.</summary>
    private static readonly TimeSpan ReportConnectTimeout = TimeSpan.FromMilliseconds(EditorLinkClient.WelcomeTimeoutMilliseconds + 1000);

    public GameSession(SceneTree tree, ProjectSettings settings, GameHostOptions? options = null)
    {
        Tree = tree ?? throw new ArgumentNullException(nameof(tree));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Options = options ?? new GameHostOptions();
        // Connect first, so everything logged from here on reaches the editor's Output panel.
        if (Options.EditorPort is { } port)
            ConnectEditor(port);
    }

    public SceneTree Tree { get; }

    public ProjectSettings Settings { get; }

    public GameHostOptions Options { get; }

    /// <summary>The scene started by <see cref="Start"/>: <c>--scene</c>, else <see cref="ProjectSettings.MainScene"/>.</summary>
    public string? StartScene => Options.Scene ?? Settings.MainScene;

    /// <summary>What <see cref="Start"/> calls after the autoloads and before a start scene of nodes, or after one of entities: a game of systems fills its world here.</summary>
    public Action<GameSetup>? Setup { get; set; }

    /// <summary>The autoload nodes, in project order.</summary>
    public IReadOnlyList<Node> Autoloads => _autoloads;

    /// <summary>
    /// The player's settings, applied when the session starts (<see cref="MainframeEngine.UserSettings.Apply"/>: after the
    /// input map is installed, before the autoloads, so they already see the player's values). Null (headless, tools,
    /// tests): the project's values only.
    /// </summary>
    public UserSettings? UserSettings { get; set; }

    /// <summary>The editor link (null without <c>--editor-port</c>).</summary>
    public EditorLinkClient? Link { get; private set; }

    /// <summary>The adaptive music side of the link (protocol 6); null until the editor sent a music command.</summary>
    internal MusicLink? Music => _music;

    /// <summary>Test seam: where recording events go (default: the editor link).</summary>
    internal Action<EditorLinkRecording>? RecordingSink { get; set; }

    /// <summary>Raised when the editor asks the game to stop; the host quits with the code.</summary>
    public event Action<ExitCode>? QuitRequested;

    /// <summary>
    /// Loads <see cref="ProjectSettings.Assemblies"/> (plus <paramref name="extra"/>) into the default context and runs
    /// their type registration, so scenes can name their node types. Unloadable names are logged.
    /// </summary>
    public static IReadOnlyList<Assembly> LoadGameAssemblies(ProjectSettings settings, params ReadOnlySpan<Assembly> extra)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var loaded = new List<Assembly>();
        foreach (var assembly in extra)
        {
            TypeRegistry.EnsureRegistered(assembly);
            loaded.Add(assembly);
        }

        foreach (var name in settings.Assemblies)
        {
            try
            {
                var assembly = Assembly.Load(new AssemblyName(name));
                TypeRegistry.EnsureRegistered(assembly);
                if (!loaded.Contains(assembly))
                    loaded.Add(assembly);
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException or ArgumentException)
            {
                Log.Error($"[Project] Game assembly '{name}' could not be loaded: {e.Message}");
            }
        }

        return loaded;
    }

    /// <summary>Installs the input map, adds the autoloads and starts the scene. False when the scene failed to load.</summary>
    public bool Start()
    {
        Prepare();
        var ok = true;
        if (StartScene is { Length: > 0 } level && ResourceLoader.IsEntityScene(level))
        {
            ok = SpawnScene(level, "start");
            CallSetup();
        }
        else if (StartScene is { Length: > 0 } scene)
        {
            CallSetup();
            try
            {
                Tree.ChangeSceneToFile(scene);
            }
            catch (Exception e) when (IsLoadError(e))
            {
                Log.Error($"[Project] Could not start scene '{scene}': {e.Message}");
                ok = false;
            }
        }
        else
        {
            CallSetup();
            WarnNoScene();
        }

        ReportStatus(force: true);
        return ok;
    }

    /// <summary>
    /// <see cref="Start"/> with the scene loaded asynchronously (ADR 0183, <see cref="SceneTree.ChangeSceneToFileAsync"/>):
    /// installs the input map and adds the autoloads now, then returns the scene's load (null when the project has no start
    /// scene). A load that fails is logged; the host decides what to do (<see cref="GameHost"/> quits with an error).
    /// </summary>
    public SceneLoad? StartAsync(SceneLoadOptions? options = null)
    {
        Prepare();
        SceneLoad? load = null;
        if (StartScene is { Length: > 0 } scene)
        {
            // The setup of a game finds the entities of its scene (SpawnScene), so it waits for them; for one of nodes it comes first.
            var isOfEntities = ResourceLoader.IsEntityScene(scene);
            if (!isOfEntities)
                CallSetup();
            load = Tree.ChangeSceneToFileAsync(scene, options);
            if (isOfEntities)
                load.Entered = CallSetup;
            load.Completed += l =>
            {
                if (l.Stage == SceneLoadStage.Failed)
                    Log.Error($"[Project] Could not start scene '{scene}': {l.Error?.Message}");
                ReportStatus(force: true);
            };
        }
        else
        {
            CallSetup();
            WarnNoScene();
        }

        ReportStatus(force: true);
        return load;
    }

    // A scene of entities goes into the world whole: nothing of it runs before the first frame. Before the game's setup, which
    // then finds its entities (the SceneEntities resource) and has the last word on the environment.
    private bool SpawnScene(string pathOrUid, string what)
    {
        try
        {
            Tree.ChangeSceneToFile(pathOrUid);
            return true;
        }
        catch (Exception e) when (IsLoadError(e))
        {
            Log.Error($"[Project] Could not {what} scene '{pathOrUid}': {e.Message}");
            return false;
        }
    }

    private void CallSetup() => Setup?.Invoke(new GameSetup(Tree, Settings));

    private static bool IsLoadError(Exception e) => e is IOException or InvalidDataException or InvalidOperationException or InvalidCastException
        or NotSupportedException or System.Text.Json.JsonException;

    private void WarnNoScene()
    {
        if (Setup is null)
            Log.Warning($"[Project] '{Settings.Name}' has no main scene (set \"mainScene\" in {ProjectSettings.FileName} or pass --scene).");
    }

    // What both starts do before the scene: the input map, the root's content scale, the canvas colour and the autoloads.
    private void Prepare()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (EngineInfo.IsDifferentRelease(Settings.EngineVersion))
            Log.Warning($"[Project] '{Settings.Name}' was made with engine {Settings.EngineVersion}; this is {EngineInfo.Version}. Upgrade the project if something misbehaves.");

        Tree.Input.Map = Settings.Input;
        Tree.LoadingScreenLook = (Settings.Loading.Screen, Settings.Name);
        Tree.MaxPhysicsStepsPerFrame = Settings.Physics.MaxStepsPerFrame;
        var window = Settings.Window;
        Tree.Root.ContentScaleMode = window.StretchMode;
        Tree.Root.ContentScaleAspect = window.StretchAspect;
        Tree.Root.ContentScaleSize = new System.Numerics.Vector2(window.Width, window.Height);
        Tree.Root.ContentScaleFactor = window.StretchScale;
        Tree.Root.ContentScaleStretch = window.StretchScaleMode;
        if (Tree.Servers.Get<CanvasServer>() is { } canvas)
            canvas.ClearColor = Settings.Rendering.CanvasClearColor;
        UserSettings?.Apply(Tree); // input overrides, volumes, window mode, frame cap, UI scale, shadows (Off still works: no visuals yet)
        AddAutoloads();
    }

    /// <summary>
    /// The update on which <c>--bake-lighting</c> bakes: the scene and what it generates when ready are in the tree. Updates
    /// count once the start scene has loaded (<see cref="SceneTree.IsLoading"/>).
    /// </summary>
    public const int BakeLightingUpdate = 3;

    private int _updates;

    /// <summary>Applies editor commands and reports status; call once per frame from the game loop (before the tree ticks).</summary>
    public void Update(in GameTime gameTime)
    {
        if (Options.BakeLighting && !Tree.IsLoading && ++_updates == BakeLightingUpdate)
        {
            QuitRequested?.Invoke(BakeLighting() ? ExitCode.Ok : ExitCode.Error);
            return;
        }

        _music?.Update(gameTime.DeltaTime, Link); // a reload applied without a socket (tools, tests) finishes too
        if (Link is not { } link)
            return;
        _framesPerSecond = gameTime.FramesPerSecond;
        while (link.TryReceiveCommand(out var command))
            Apply(command);
        _profiler?.Poll();
        _sinceStatus += gameTime.DeltaTime;
        ReportStatus(force: false);
    }

    /// <summary>
    /// <c>--bake-lighting</c> (ADR 0170): bakes every <see cref="LightProbeVolume"/> and every entity with a <see cref="LightProbeBake"/>, and saves
    /// each one's data where the last bake (<see cref="LightProbeVolume.Data"/>) already lives, else next to the scene as <c>&lt;scene&gt;-lighting.mfres</c>
    /// (plus its <c>.mfprobes</c> file), under <see cref="ProjectSettings.ProjectDirectory"/> (pass <c>--project</c> with the
    /// source folder to write the files to commit). False when there was nothing to bake or a save failed.
    /// </summary>
    public bool BakeLighting()
    {
        var volumes = new List<(string Name, LightProbeData? Data, Func<ProbeBakeResult> Bake)>();
        Collect(Tree.Root);
        if (Tree.WorldOrNull is { } world)
        {
            foreach (var entity in world.LightProbeBakes.Volumes())
            {
                var data = world.TryGet<LightProbes>(entity, out var probes) ? probes.Data.Value : null;
                volumes.Add(($"entity {entity}", data, () => world.LightProbeBakes.Bake(entity)));
            }
        }

        if (volumes.Count == 0)
        {
            Log.Error("[Bake] --bake-lighting: the scene has no LightProbeVolume and no LightProbeBake.");
            return false;
        }

        var scene = CurrentScenePath();
        var ok = true;
        for (var i = 0; i < volumes.Count; i++)
        {
            var (name, data, bake) = volumes[i];
            var target = data?.ResourcePath;
            if (string.IsNullOrEmpty(target))
            {
                var stem = string.IsNullOrEmpty(scene) ? "scene" : Path.ChangeExtension(scene, null);
                target = (i == 0 ? stem : $"{stem}-{i}") + "-lighting.mfres";
            }

            // Into the project's folder (--project: the source tree, so the bake can be committed); a project-relative path
            // otherwise resolves against the application's folder, a build output copy.
            if (!Path.IsPathRooted(target) && Settings.ProjectDirectory is { } projectDirectory)
                target = Path.GetFullPath(target, projectDirectory);
            var result = bake();
            try
            {
                result.Data.Save(target);
                Log.Info($"[Bake] '{name}': {result.Probes} probes in {result.Elapsed.TotalSeconds:0.00} s, saved to {target} " +
                         $"(hash {result.Data.BakeHash[..12]}).");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[Bake] '{name}': could not save {target}: {e.Message}");
                ok = false;
            }
        }

        return ok;

        void Collect(Node node)
        {
            if (node is LightProbeVolume volume)
                volumes.Add((volume.Name, volume.Data, () => volume.Bake()));
            foreach (var child in node.Children)
                Collect(child);
        }
    }

    /// <summary>
    /// Lets the editor start and stop <paramref name="recorder"/> and hear about it: <c>Started</c> and <c>Stopped</c> are
    /// forwarded as <see cref="EditorLinkRecording"/> events, in order (the host calls this once the recorder exists).
    /// </summary>
    public void AttachRecorder(GameRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        _recorder = recorder;
        recorder.Started += () => SendRecording(new EditorLinkRecording(EditorLinkRecordingState.Started, recorder.OutputPath ?? "", 0f, 0, 0, ""));
        recorder.Stopped += result => SendRecording(ToLink(result));
    }

    /// <summary>A finished recording as the editor sees it: Failed when the recorder reported an error, else Stopped.</summary>
    internal static EditorLinkRecording ToLink(RecordingResult result) => new(
        result.Error is null ? EditorLinkRecordingState.Stopped : EditorLinkRecordingState.Failed,
        result.Path, (float)result.DurationSeconds, result.DroppedFrames, result.DuplicatedFrames, result.Error ?? "");

    private void SendRecording(in EditorLinkRecording recording)
    {
        if (RecordingSink is { } sink)
            sink(recording);
        else
            Link?.SendRecording(recording);
    }

    /// <summary>
    /// Tells the editor a recording could not start (the host's <c>--record</c>, which the editor's Play and Record passes):
    /// without it the editor would only see the game quit. Delivered before the goodbye even when the game quits before
    /// the link has connected (<see cref="Shutdown"/> waits briefly for the connection).
    /// </summary>
    internal void ReportRecordingFailed(string path, string message)
    {
        _mustReportRecording = true;
        SendRecording(new EditorLinkRecording(EditorLinkRecordingState.Failed, path, 0f, 0, 0, message));
    }

    // Start can throw for ordinary reasons (no ffmpeg, bad path, already recording): the editor hears why instead of
    // waiting for a Started that never comes, and a recording already running is left alone.
    private void StartRecording(string path)
    {
        if (_recorder is not { } recorder)
        {
            SendRecording(new EditorLinkRecording(EditorLinkRecordingState.Failed, path, 0f, 0, 0,
                "This game has no recorder (it is headless or was not started by GameHost)."));
            return;
        }

        if (recorder.IsRecording)
        {
            // Already recording (--record started it, and the editor's Start crossed that Started): the editor learns what
            // is running instead of a failure. A recording still finalising is refused by Start below.
            SendRecording(new EditorLinkRecording(EditorLinkRecordingState.Started, recorder.OutputPath ?? path, 0f, 0, 0, ""));
            return;
        }

        try
        {
            recorder.Start(new RecordingOptions { Path = path, Fps = Options.FixedFps > 0 ? Options.FixedFps : 60 });
        }
        catch (Exception e) when (e is FfmpegNotFoundException or IOException or InvalidOperationException
                                      or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error($"[Recorder] {e.Message}");
            SendRecording(new EditorLinkRecording(EditorLinkRecordingState.Failed, path, 0f, 0, 0, e.Message));
        }
    }

    /// <summary>Executes one editor command (public so tools and tests can drive a session without a socket).</summary>
    public void Apply(in EditorLinkCommand command)
    {
        switch (command.Kind)
        {
            case EditorCommandKind.Stop:
                Log.Info("[EditorLink] Stop requested by the editor.");
                _reportedState = GameRunState.Stopping;
                QuitRequested?.Invoke(ExitCode.Ok);
                break;
            case EditorCommandKind.Pause:
                Tree.Paused = true;
                break;
            case EditorCommandKind.Resume:
                Tree.Paused = false;
                break;
            case EditorCommandKind.ReloadScene:
                ReloadScene(string.IsNullOrEmpty(command.Argument) ? null : command.Argument);
                break;
            case EditorCommandKind.Ping:
                break; // answered by the report below
            case EditorCommandKind.RequestTree:
                Link?.SendTree(SnapshotTree(Tree.Root, out var truncated), truncated);
                break;
            case EditorCommandKind.RequestArchetypes:
                Link?.SendArchetypes(Tree.WorldOrNull is { } world ? WorldInspector.Archetypes(world) : []);
                break;
            case EditorCommandKind.RequestEntities:
                Link?.SendEntities(ListEntities(command.Argument));
                break;
            case EditorCommandKind.RequestEntity:
                Link?.SendEntity(DescribeEntity(command.Argument));
                break;
            case EditorCommandKind.StartRecording:
                StartRecording(command.Argument);
                break;
            case EditorCommandKind.StopRecording:
                _recorder?.Stop(); // Stopped (with the file) follows once finalising is done
                break;
            case EditorCommandKind.ProfilerStart when Link is { } profileLink:
                _profiler ??= new ProfilerStreamer(profileLink);
                _profiler.EncoderBoundaries = Tree.Servers.Render?.Vulkan?.GpuProfiler.SamplesAtEncoderBoundaries ?? false;
                _profiler.Start(command.Argument);
                Log.Info("[Profiler] Streaming frames to the editor.");
                break;
            case EditorCommandKind.ProfilerStop:
                _profiler?.Stop();
                break;
            case EditorCommandKind.WatchMusic or EditorCommandKind.UnwatchMusic or EditorCommandKind.SetMusicParameter
                or EditorCommandKind.TriggerMusicStinger or EditorCommandKind.GoToMusicSection or EditorCommandKind.ReloadMusic:
                (_music ??= new MusicLink(Tree)).Apply(command);
                break;
        }

        ReportStatus(force: true);
    }

    private EditorLinkEntity[] ListEntities(string argument)
    {
        if (Tree.WorldOrNull is not { } world || argument.Split('\n') is not [var first, var second]
            || !int.TryParse(first, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var archetype)
            || !int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out var skip))
            return [];
        var entities = new Entity[EditorLinkProtocol.MaxEntities];
        var count = WorldInspector.Entities(world, archetype, skip, entities);
        return Array.ConvertAll(entities[..count], entity => new EditorLinkEntity(entity, WorldInspector.NameOf(world, entity)));
    }

    private EditorLinkEntityValues DescribeEntity(string argument)
    {
        _ = ulong.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var bits); // 0, the null entity, if it is no number
        var entity = Entity.FromBits(bits);
        return Tree.WorldOrNull is { } world
            ? new EditorLinkEntityValues(entity, WorldInspector.NameOf(world, entity), WorldInspector.Describe(world, entity))
            : new EditorLinkEntityValues(entity, "", []);
    }

    /// <summary>
    /// The tree under <paramref name="root"/> depth-first (the root at depth 0), at most
    /// <see cref="EditorLinkProtocol.MaxTreeNodes"/> nodes: what the editor's remote scene tree shows.
    /// </summary>
    public static EditorLinkTreeNode[] SnapshotTree(Node root, out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(root);
        var nodes = new List<EditorLinkTreeNode>(256);
        var stack = new Stack<(Node Node, int Depth)>();
        stack.Push((root, 0));
        truncated = false;
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            if (nodes.Count == EditorLinkProtocol.MaxTreeNodes)
            {
                truncated = true;
                break;
            }

            nodes.Add(new EditorLinkTreeNode(depth, node.Name, node.GetType().Name));
            var children = node.Children;
            for (var i = children.Count - 1; i >= 0; i--)
                stack.Push((children[i], depth + 1));
        }

        return nodes.ToArray();
    }

    /// <summary>
    /// Re-reads cached scenes from disk and restarts <paramref name="pathOrUid"/> (default: the current scene's file,
    /// else <see cref="StartScene"/>). Autoloads are kept. False when there is nothing to load or loading failed.
    /// </summary>
    public bool ReloadScene(string? pathOrUid = null)
    {
        var target = pathOrUid ?? Tree.CurrentScenePath ?? StartScene;
        if (string.IsNullOrEmpty(target))
        {
            Log.Warning("[Project] Reload scene: no scene to reload.");
            return false;
        }

        ResourceLoader.RefreshCachedScenes();
        if (ResourceLoader.IsEntityScene(target))
        {
            if (!SpawnScene(target, "reload"))
                return false;
            Log.Info($"[Project] Reloaded scene '{target}'.");
            return true;
        }

        try
        {
            Tree.ChangeSceneToFile(target);
            Log.Info($"[Project] Reloaded scene '{target}'.");
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or InvalidCastException or NotSupportedException
                                      or System.Text.Json.JsonException)
        {
            Log.Error($"[Project] Could not reload scene '{target}': {e.Message}");
            return false;
        }
    }

    /// <summary>Tells the editor the game is exiting (flushes queued logs, waits briefly) and closes the link.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DisconnectEditor(ExitCode.Ok);
    }

    /// <summary>Like <see cref="Dispose"/> but reports <paramref name="exitCode"/> to the editor.</summary>
    public void Shutdown(ExitCode exitCode)
    {
        if (_disposed)
            return;
        _disposed = true;
        DisconnectEditor(exitCode);
    }

    private void ConnectEditor(int port)
    {
        Link = new EditorLinkClient(port, new EditorLinkHello(EditorLinkProtocol.Version, Environment.ProcessId, Settings.Name, EngineInfo.Version));
        _linkSink = new EditorLinkLogSink(Link);
        Log.AddSink(_linkSink);
        _crashSink = new EditorLinkCrashSink(Link); // G15: a crash reaches the editor before the goodbye
        CrashReporter.AddSink(_crashSink);
        Log.Info($"[EditorLink] Connecting to the editor on localhost:{port}.");
    }

    private void DisconnectEditor(ExitCode exitCode)
    {
        _profiler?.Dispose();
        _profiler = null;
        if (Link is null)
            return;
        if (_linkSink is not null)
            Log.RemoveSink(_linkSink);
        _linkSink = null;
        if (_crashSink is not null)
            CrashReporter.RemoveSink(_crashSink);
        _crashSink = null;
        if (_mustReportRecording && !Link.IsConnected)
        {
            // A game that fails its --record start quits on its first update, which can beat the link's connection: give it
            // a moment, or the editor never hears why (the goodbye, and the queued failure with it, need a connection).
            var deadline = DateTime.UtcNow + ReportConnectTimeout;
            while (!Link.IsConnected && DateTime.UtcNow < deadline)
                Thread.Sleep(10);
        }

        Link.ReportStatus(new EditorLinkStatus(GameRunState.Stopping, Tree.ProcessFrames, 0f, CurrentScenePath()));
        Link.SendGoodbye((int)exitCode, TimeSpan.FromSeconds(1));
        Link.Dispose();
        Link = null;
    }

    private void AddAutoloads()
    {
        foreach (var autoload in Settings.Autoloads)
        {
            if (!autoload.Enabled)
                continue;
            if (Tree.Root.GetNodeOrNull(autoload.Name) is not null)
            {
                Log.Error($"[Project] Autoload '{autoload.Name}': /root/{autoload.Name} already exists.");
                continue;
            }

            try
            {
                var node = CreateAutoload(autoload);
                node.Name = autoload.Name;
                Tree.Root.AddChild(node);
                _autoloads.Add(node);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or InvalidCastException or NotSupportedException
                                          or System.Text.Json.JsonException)
            {
                Log.Error($"[Project] Autoload '{autoload.Name}' could not be created: {e.Message}");
            }
        }
    }

    private Node CreateAutoload(AutoloadSettings autoload)
    {
        if (autoload.Scene is { Length: > 0 } scene)
        {
            // The autoload holds its scene for the whole run (released with the cache at shutdown).
            var packed = ResourceLoader.Load<PackedScene>(scene);
            _autoloadScenes.Add(packed);
            return packed.Instantiate();
        }

        if (autoload.Type is { Length: > 0 } type)
            return TypeRegistry.CreateNode(type);
        throw new InvalidOperationException("needs a scene or a type");
    }

    private void ReportStatus(bool force)
    {
        if (Link is not { } link)
            return;
        var state = _reportedState == GameRunState.Stopping ? GameRunState.Stopping
            : Tree.Paused ? GameRunState.Paused : GameRunState.Running;
        if (!force && state == _reportedState && _sinceStatus < StatusInterval)
            return;
        _reportedState = state;
        _sinceStatus = 0f;
        link.ReportStatus(new EditorLinkStatus(state, Tree.ProcessFrames, _framesPerSecond, CurrentScenePath()));
    }

    private string CurrentScenePath() => Tree.CurrentScenePath ?? string.Empty;
}

/// <summary>
/// Sends this run's crash reports to the editor (<see cref="EditorLinkMessageType.CrashReport"/>, protocol 5), waiting at
/// most <see cref="Timeout"/> on the way down so the frame is out before the process dies.
/// </summary>
internal sealed class EditorLinkCrashSink(EditorLinkClient client) : ICrashSink
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    public void OnCrash(CrashReport report)
    {
        // A crash in the first frames can beat the link's connection: give it the same moment the report gets.
        var deadline = DateTime.UtcNow + Timeout;
        while (!client.IsConnected && DateTime.UtcNow < deadline)
            Thread.Sleep(10);
        var json = System.Text.Encoding.UTF8.GetString(report.ToJson());
        if (!client.SendCrashReport(new EditorLinkCrashReport(json, report.Folder ?? ""), Timeout))
            Log.Warning("[EditorLink] The crash report did not reach the editor (not connected, too large or timed out).");
    }
}
