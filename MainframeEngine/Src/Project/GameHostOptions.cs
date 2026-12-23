using System.Globalization;

namespace MainframeEngine;

/// <summary>
/// <see cref="GameHost"/>'s command line:
/// <list type="table">
/// <item><term><c>--project &lt;path&gt;</c></term><description><c>project.mfproj</c> (or its folder); default: next to the app</description></item>
/// <item><term><c>--scene &lt;uid|path&gt;</c></term><description>start this scene instead of the project's main scene (editor "play scene")</description></item>
/// <item><term><c>--editor-port &lt;n&gt;</c></term><description>connect to the editor on <c>localhost:n</c> (logs, status, commands)</description></item>
/// <item><term><c>--max-frames &lt;n&gt;</c></term><description>quit after n rendered frames (CI smoke runs)</description></item>
/// <item><term><c>--fixed-fps &lt;n&gt;</c></term><description>every update gets a 1/n s delta (deterministic runs)</description></item>
/// <item><term><c>--time-scale &lt;x&gt;</c></term><description>start with <see cref="SceneTree.TimeScale"/> x (0–100): game time runs x times as fast; with <c>--fixed-fps</c> each update is still 1/n s of real time and x/n s of game time</description></item>
/// <item><term><c>--headless</c></term><description>no window, Vulkan or audio device: a dedicated server (<see cref="HeadlessHost"/>)</description></item>
/// <item><term><c>--hidden</c></term><description>create the window hidden</description></item>
/// <item><term><c>--no-vsync</c></term><description>start with VSync off</description></item>
/// <item><term><c>--no-log-file</c></term><description>do not write <c>{user data}/{game}/logs/{game}.log</c></description></item>
/// <item><term><c>--validation</c></term><description>enable the Vulkan validation layers</description></item>
/// <item><term><c>--locale &lt;name&gt;</c></term><description>start in this locale (the player's choice) instead of the project's <c>defaultLocale</c></description></item>
/// <item><term><c>--frame-capture</c></term><description>allow <see cref="SceneTree.CaptureFrame"/> (game screenshot harnesses)</description></item>
/// <item><term><c>--screenshot &lt;file.png&gt;</c></term><description>save the frame <c>--max-frames</c> ends on (frame 60 without it) as a PNG (smoke runs, CI)</description></item>
/// <item><term><c>--screenshot-at &lt;frames&gt;</c></term><description>save several frames of one run, counted like <c>--screenshot</c>'s (<c>60,300,600</c>), as <c>frame-000060.png</c>… in <c>--screenshot-dir</c></description></item>
/// <item><term><c>--screenshot-dir &lt;folder&gt;</c></term><description>where <c>--screenshot-at</c> saves (default <c>screenshots</c>)</description></item>
/// <item><term><c>--seed &lt;n&gt;</c></term><description>seed <see cref="GameRandom"/>, so the run's random numbers repeat (default: the clock, logged)</description></item>
/// <item><term><c>--record-input &lt;file.mfinput&gt;</c></term><description>record keyboard, mouse and gamepad input by fixed tick (docs/input/input-replay.md)</description></item>
/// <item><term><c>--replay-input &lt;file.mfinput&gt;</c></term><description>replay a recording instead of the devices: sets <c>--fixed-fps</c>, <c>--seed</c> and <c>--scene</c> from the file unless given, <c>--sync-load</c> and deterministic 3D physics</description></item>
/// <item><term><c>--watch-out &lt;file.jsonl&gt;</c></term><description>write watched values per update and the run's events (<c>mfe upgrade baseline</c>, docs/upgrade/2.0/sameness.md)</description></item>
/// <item><term><c>--watch &lt;file.json&gt;</c></term><description>the values <c>--watch-out</c> writes (default: every moving physics body's position and rotation)</description></item>
/// <item><term><c>--dev-overlay</c></term><description>start with the developer overlay (F12) shown (QA screenshots)</description></item>
/// <item><term><c>--sync-load</c></term><description>load the start scene synchronously, without the loading screen (ADR 0183; as <c>loading.async</c> false)</description></item>
/// <item><term><c>--loading-hold &lt;seconds&gt;</c></term><description>keep the loading screen up at least this long before the scene enters (QA of its look)</description></item>
/// <item><term><c>--loading-screenshot &lt;file.png&gt;</c></term><description>save the loading screen's first frame at or past half progress as a PNG (QA)</description></item>
/// <item><term><c>--bake-lighting</c></term><description>bake every <see cref="LightProbeVolume"/> of the start scene once it is ready, save the data and quit (ADR 0170; works with <c>--headless</c>)</description></item>
/// <item><term><c>--record &lt;file.mp4&gt;</c></term><description>record gameplay with ffmpeg until quit (live; offline with <c>--fixed-fps</c>) and write <c>file.mp4.mfcap.json</c>; not with <c>--headless</c></description></item>
/// <item><term><c>--record-scale &lt;n&gt;</c></term><description>fixed content scale for the recording (a 1920×1080-point window at 2 is 4K)</description></item>
/// <item><term><c>--ffmpeg &lt;path&gt;</c></term><description>the ffmpeg executable to record with (else <c>MAINFRAME_FFMPEG</c>, <c>PATH</c>, common install folders)</description></item>
/// <item><term><c>--profile</c></term><description>the frame profiler records from the first frame (G10; <see cref="ProfilerOptions.RecordFromStart"/>)</description></item>
/// <item><term><c>--profile-trace &lt;file.json&gt;</c></term><description>record, and write a Chrome trace (Perfetto) on exit, or after <c>--profile-frames</c> and then quit</description></item>
/// <item><term><c>--profile-frames &lt;n&gt;</c></term><description>how many loaded frames the trace keeps (loading frames excluded, like <c>--max-frames</c>)</description></item>
/// </list>
/// Arguments the host does not know are kept in <see cref="Remaining"/> for the game. Everything after <c>++</c> is the
/// game's own and is never parsed by the host (<see cref="UserArgs"/>, Godot's <c>OS.get_cmdline_user_args</c>), so a game
/// flag may share a name with a host flag (<c>-- --screenshot a.png ++ --screenshot b.png</c>).
/// </summary>
public sealed record GameHostOptions
{
    public string? ProjectPath { get; init; }

    public string? Scene { get; init; }

    public int? EditorPort { get; init; }

    public int MaxFrames { get; init; }

    public int FixedFps { get; init; }

    /// <summary><c>--time-scale</c>: the tree's starting <see cref="SceneTree.TimeScale"/>.</summary>
    public float TimeScale { get; init; } = 1f;

    public bool Hidden { get; init; }

    /// <summary><c>--windowed</c>: open windowed at the project's size, whatever its <see cref="WindowSettings.Mode"/> or the player's choice.</summary>
    public bool Windowed { get; init; }

    /// <summary><c>--headless</c>: run without a window, renderer or audio device (<see cref="HeadlessHost"/>).</summary>
    public bool Headless { get; init; }

    public bool NoVSync { get; init; }

    public bool LogFile { get; init; } = true;

    public bool Validation { get; init; }

    /// <summary><c>--frame-capture</c>: the game may capture frames (implied by <c>--screenshot</c>).</summary>
    public bool FrameCapture { get; init; }

    /// <summary>The starting locale, overriding <see cref="LocalizationProjectSettings.DefaultLocale"/>.</summary>
    public string? Locale { get; init; }

    /// <summary><c>--bake-lighting</c>: bake the start scene's light probe volumes, save them and quit (<see cref="GameSession"/>).</summary>
    public bool BakeLighting { get; init; }

    /// <summary><c>--dev-overlay</c>: the developer overlay starts visible.</summary>
    public bool DevOverlay { get; init; }

    /// <summary><c>--sync-load</c>: load the start scene synchronously, without a loading screen (ADR 0183).</summary>
    public bool SyncLoad { get; init; }

    /// <summary><c>--loading-hold</c>: the start scene's load waits at least this many seconds before the scene enters.</summary>
    public float LoadingHoldSeconds { get; init; }

    /// <summary><c>--loading-screenshot</c>: PNG of the loading screen at half progress (enables frame capture).</summary>
    public string? LoadingScreenshotPath { get; init; }

    /// <summary><c>--record</c>: the video to record to. Null when not recording from the command line.</summary>
    public string? RecordPath { get; init; }

    /// <summary><c>--record-scale</c>: <see cref="EngineOptions.ContentScale"/> for the recording; 0 leaves it alone.</summary>
    public float RecordScale { get; init; }

    /// <summary><c>--ffmpeg</c>: the encoder executable. See <see cref="FfmpegResolver"/> for the lookup order.</summary>
    public string? FfmpegPath { get; init; }

    /// <summary><c>--profile</c>: the profiler records from the first frame.</summary>
    public bool Profile { get; init; }

    /// <summary><c>--profile-trace</c>: where to write the trace (implies <see cref="Profile"/>).</summary>
    public string? ProfileTracePath { get; init; }

    /// <summary><c>--profile-frames</c>: loaded frames in the trace (0: the whole history, written on exit).</summary>
    public int ProfileFrames { get; init; }

    /// <summary>Recording with a fixed timestep: deterministic, any resolution, audio from the manual null device.</summary>
    public bool RecordOffline => RecordPath is not null && FixedFps > 0;

    /// <summary>PNG path for <c>--screenshot</c> (enables frame capture).</summary>
    public string? ScreenshotPath { get; init; }

    /// <summary><c>--screenshot-at</c>: the updates to save, ascending and distinct (enables frame capture).</summary>
    public IReadOnlyList<int> ScreenshotAt { get; init; } = [];

    /// <summary><c>--screenshot-dir</c>: the folder <c>--screenshot-at</c> saves <c>frame-NNNNNN.png</c> files to.</summary>
    public string ScreenshotDirectory { get; init; } = "screenshots";

    /// <summary>The file <c>--screenshot-at</c> saves update <paramref name="frame"/> to.</summary>
    public string ScreenshotAtPath(int frame) =>
        Path.Combine(ScreenshotDirectory, string.Create(CultureInfo.InvariantCulture, $"frame-{frame:D6}.png"));

    /// <summary><c>--seed</c>: the <see cref="GameRandom.Seed"/> of the run; null leaves the clock's.</summary>
    public int? Seed { get; init; }

    /// <summary><c>--record-input</c>: the <c>.mfinput</c> file to record device input to.</summary>
    public string? RecordInputPath { get; init; }

    /// <summary><c>--replay-input</c>: the <c>.mfinput</c> file to replay instead of the devices (see <see cref="WithInputReplay"/>).</summary>
    public string? ReplayInputPath { get; init; }

    /// <summary><c>--watch-out</c>: the JSON Lines file watched values and events are written to (<see cref="WatchRun"/>).</summary>
    public string? WatchOutPath { get; init; }

    /// <summary><c>--watch</c>: the watch list (<c>upgrade/watch.json</c>); null watches every moving physics body.</summary>
    public string? WatchPath { get; init; }

    /// <summary>The loaded <see cref="ReplayInputPath"/>, once <see cref="WithInputReplay"/> has read it.</summary>
    internal InputReplay? Replay { get; init; }

    /// <summary>
    /// With <c>--replay-input</c>: loads the file and returns options that repeat its run. <c>--fixed-fps</c>,
    /// <c>--seed</c> and <c>--scene</c> come from its header unless the command line gave them, the start scene loads
    /// synchronously, and <paramref name="settings"/>' 3D physics become deterministic. Without it: these options.
    /// <see cref="GameHost.Run"/> calls it; throws <see cref="IOException"/> or <see cref="InvalidDataException"/> for a
    /// file that cannot be read.
    /// </summary>
    public GameHostOptions WithInputReplay(ProjectSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (ReplayInputPath is not { } path)
            return this;
        var replay = InputReplay.Load(path);
        var header = replay.Header;
        settings.Physics.Physics3D.Deterministic = true;
        return this with
        {
            Replay = replay,
            FixedFps = FixedFps > 0 ? FixedFps : header.FixedFps,
            Seed = Seed ?? header.Seed,
            Scene = Scene ?? (header.Scene.Length > 0 ? header.Scene : null),
            SyncLoad = true,
        };
    }

    /// <summary>The update on which <c>--screenshot</c> is taken: the last of <see cref="MaxFrames"/>, else the 60th.</summary>
    public int ScreenshotFrame => MaxFrames > 0 ? MaxFrames : 60;

    /// <summary>Arguments not consumed by the host, in order.</summary>
    public IReadOnlyList<string> Remaining { get; init; } = [];

    /// <summary>The arguments after the first <c>++</c>, untouched (empty without one).</summary>
    public IReadOnlyList<string> UserArgs { get; init; } = [];

    /// <summary>The separator before the game's own arguments.</summary>
    public const string UserArgsSeparator = "++";

    /// <summary>Parses <paramref name="args"/>; throws <see cref="ArgumentException"/> on a missing or invalid value.</summary>
    public static GameHostOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new GameHostOptions();
        var remaining = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == UserArgsSeparator)
                return Validated(options with { Remaining = remaining, UserArgs = [.. args.Skip(i + 1)] });
            switch (arg)
            {
                case "--project":
                    options = options with { ProjectPath = Value(args, ref i) };
                    break;
                case "--scene":
                    options = options with { Scene = Value(args, ref i) };
                    break;
                case "--editor-port":
                    options = options with { EditorPort = Int(args, ref i, 1, 65535) };
                    break;
                case "--max-frames":
                    options = options with { MaxFrames = Int(args, ref i, 1, int.MaxValue) };
                    break;
                case "--fixed-fps":
                    options = options with { FixedFps = Int(args, ref i, 1, 1000) };
                    break;
                case "--time-scale":
                    options = options with { TimeScale = TimeScaleArg(args, ref i) };
                    break;
                case "--headless":
                    options = options with { Headless = true };
                    break;
                case "--hidden":
                    options = options with { Hidden = true };
                    break;
                case "--windowed":
                    options = options with { Windowed = true };
                    break;
                case "--frame-capture":
                    options = options with { FrameCapture = true };
                    break;
                case "--no-vsync":
                    options = options with { NoVSync = true };
                    break;
                case "--no-log-file":
                    options = options with { LogFile = false };
                    break;
                case "--validation":
                    options = options with { Validation = true };
                    break;
                case "--locale":
                    options = options with { Locale = Value(args, ref i) };
                    break;
                case "--screenshot":
                    options = options with { ScreenshotPath = Value(args, ref i) };
                    break;
                case "--screenshot-at":
                    options = options with { ScreenshotAt = Frames(args, ref i) };
                    break;
                case "--screenshot-dir":
                    options = options with { ScreenshotDirectory = Value(args, ref i) };
                    break;
                case "--seed":
                    options = options with { Seed = Seed32(args, ref i) };
                    break;
                case "--record-input":
                    options = options with { RecordInputPath = Value(args, ref i) };
                    break;
                case "--replay-input":
                    options = options with { ReplayInputPath = Value(args, ref i) };
                    break;
                case "--watch-out":
                    options = options with { WatchOutPath = Value(args, ref i) };
                    break;
                case "--watch":
                    options = options with { WatchPath = Value(args, ref i) };
                    break;
                case "--bake-lighting":
                    options = options with { BakeLighting = true };
                    break;
                case "--dev-overlay":
                    options = options with { DevOverlay = true };
                    break;
                case "--sync-load":
                    options = options with { SyncLoad = true };
                    break;
                case "--loading-hold":
                    options = options with { LoadingHoldSeconds = Seconds(args, ref i) };
                    break;
                case "--loading-screenshot":
                    options = options with { LoadingScreenshotPath = Value(args, ref i) };
                    break;
                case "--record":
                    options = options with { RecordPath = Value(args, ref i) };
                    break;
                case "--record-scale":
                    options = options with { RecordScale = Scale(args, ref i) };
                    break;
                case "--ffmpeg":
                    options = options with { FfmpegPath = Value(args, ref i) };
                    break;
                case "--profile":
                    options = options with { Profile = true };
                    break;
                case "--profile-trace":
                    options = options with { ProfileTracePath = Value(args, ref i) };
                    break;
                case "--profile-frames":
                    options = options with { ProfileFrames = Int(args, ref i, 1, 1_000_000) };
                    break;
                default:
                    remaining.Add(arg);
                    break;
            }
        }

        return Validated(options with { Remaining = remaining });
    }

    // Combinations no single flag can reject on its own.
    private static GameHostOptions Validated(GameHostOptions options)
    {
        if (options.Headless && options.RecordPath is not null)
            throw new ArgumentException("--record needs a window: --headless has no renderer to record (drop one of the two).");
        if (options.RecordInputPath is not null && options.ReplayInputPath is not null)
            throw new ArgumentException("--record-input and --replay-input cannot be combined: a replay ignores the devices.");
        if (options.WatchPath is not null && options.WatchOutPath is null)
            throw new ArgumentException("--watch names the values to write: it needs --watch-out <file>.");
        if (options.Headless && options.WatchOutPath is not null)
            throw new ArgumentException("--watch-out is not written by --headless runs (drop one of the two).");
        if (options.Headless && options.ScreenshotAt.Count > 0)
            throw new ArgumentException("--screenshot-at needs a window: --headless has no renderer (drop one of the two).");
        if (options.ProfileFrames > 0 && options.ProfileTracePath is null)
            throw new ArgumentException("--profile-frames needs --profile-trace <file.json> (the trace it limits).");
        return options;
    }

    /// <summary><paramref name="options"/> with the command line overrides applied.</summary>
    public EngineOptions Apply(EngineOptions options)
    {
        if (MaxFrames > 0)
            options.MaxFrames = MaxFrames;
        if (FixedFps > 0)
            options.FixedDeltaTime = 1f / FixedFps;
        options.TimeScale = TimeScale;
        if (Hidden)
            options.WindowVisible = false;
        // Automated runs capture at the project's size: never maximized or fullscreen.
        if (Windowed || Hidden || MaxFrames > 0 || ScreenshotPath is not null || LoadingScreenshotPath is not null || RecordPath is not null
            || ScreenshotAt.Count > 0 || ReplayInputPath is not null)
            options.WindowMode = WindowMode.Windowed;
        if (NoVSync)
            options.VSync = false;
        if (Validation)
            options.EnableValidation = true;
        if (Locale is not null)
            options.Locale = Locale;
        if (ScreenshotPath is not null || LoadingScreenshotPath is not null || FrameCapture || ScreenshotAt.Count > 0)
            options.EnableFrameCapture = true;
        if (DevOverlay)
            options.DevOverlayVisible = true;
        if (RecordPath is not null)
            options.EnableFrameCapture = true;
        if (RecordScale > 0f)
            options.ContentScale = RecordScale;
        if (RecordOffline)
            options.Audio.Device = AudioDeviceMode.NullManual;
        if (Profile || ProfileTracePath is not null)
        {
            // The history must hold the trace's frames (plus the frames it waits for the GPU zones).
            var profiler = options.Profiler ?? new ProfilerOptions();
            options.Profiler = profiler with
            {
                RecordFromStart = true,
                HistoryFrames = Math.Max(profiler.HistoryFrames, ProfileFrames + 8),
                // ~1000 events a frame, so the trace's frames keep their events (24 bytes each; at most 4M events).
                EventCapacity = ProfileFrames > 0 ? Math.Clamp(ProfileFrames * 1024, profiler.EventCapacity, 1 << 22) : profiler.EventCapacity,
            };
        }

        return options;
    }

    private static string Value(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{name} needs a value.");
        return args[++i];
    }

    // --screenshot-at 60,300,600: sorted and distinct, so the host walks it once.
    private static int[] Frames(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        var text = Value(args, ref i);
        var frames = new SortedSet<int>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var frame) || frame < 1)
                throw new ArgumentException($"{name} must be a comma-separated list of frames from 1 (got '{text}').");
            frames.Add(frame);
        }

        return [.. frames];
    }

    private static int Seed32(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        // A negative seed starts with '-', never "--", so Value accepts it.
        var text = Value(args, ref i);
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException($"{name} must be an integer between {int.MinValue} and {int.MaxValue} (got '{text}').");
        return value;
    }

    private static float Seconds(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        var text = Value(args, ref i);
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !(value >= 0f) || value > 3600f)
            throw new ArgumentException($"{name} must be a number of seconds between 0 and 3600 (got '{text}').");
        return value;
    }

    private static float Scale(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        var text = Value(args, ref i);
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !(value > 0f) || value > 4f)
            throw new ArgumentException($"{name} must be a scale above 0 and at most 4 (got '{text}').");
        return value;
    }

    private static float TimeScaleArg(IReadOnlyList<string> args, ref int i)
    {
        var name = args[i];
        var text = Value(args, ref i);
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !(value >= 0f) || value > 100f)
            throw new ArgumentException($"{name} must be a time scale between 0 and 100 (got '{text}').");
        return value;
    }

    private static int Int(IReadOnlyList<string> args, ref int i, int min, int max)
    {
        var name = args[i];
        var text = Value(args, ref i);
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw new ArgumentException($"{name} must be an integer between {min} and {max} (got '{text}').");
        return value;
    }
}
