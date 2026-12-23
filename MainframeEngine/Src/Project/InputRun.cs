namespace MainframeEngine;

/// <summary>
/// <c>--seed</c>, <c>--record-input</c> and <c>--replay-input</c> for <see cref="GameHost"/> and
/// <see cref="HeadlessHost"/>: seeds <see cref="GameRandom"/>, then records the devices to an <c>.mfinput</c> file or
/// replays one, keyed by the fixed ticks since the start scene entered (docs/input/input-replay.md).
/// </summary>
internal sealed class InputRun : IDisposable
{
    private const int FlushEveryUpdates = 120;

    private readonly SceneTree _tree;
    private readonly InputRecorder? _recorder;
    private readonly InputReplay? _replay;
    private readonly string? _recordPath;
    private int _updates;

    private InputRun(SceneTree tree, InputRecorder? recorder, string? recordPath, InputReplay? replay)
    {
        _tree = tree;
        _recorder = recorder;
        _recordPath = recordPath;
        _replay = replay;
    }

    /// <summary>
    /// Seeds the run and opens the recording or the replay <paramref name="options"/> ask for; null when they ask for
    /// neither. Throws <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/> or
    /// <see cref="InvalidDataException"/> when the file cannot be written or read.
    /// </summary>
    public static InputRun? For(GameHostOptions options, ProjectSettings settings, SceneTree tree)
    {
        if (options.Seed is { } seed)
            GameRandom.Seed = seed;
        Log.Info($"[GameHost] Random seed {GameRandom.Seed} (--seed {GameRandom.Seed} repeats it).");

        if (options.ReplayInputPath is { } replayPath)
        {
            var replay = options.Replay ?? InputReplay.Load(replayPath);
            replay.Rewind();
            tree.Input.DevicesIgnored = true;
            Log.Info($"[Input] Replaying {replay.Count} events from {Path.GetFullPath(replayPath)} (to tick {replay.LastTick}); devices are ignored.");
            return new InputRun(tree, null, null, replay);
        }

        if (options.RecordInputPath is not { } path)
            return null;
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        var header = new InputReplayHeader
        {
            Project = settings.Name,
            Scene = options.Scene ?? settings.MainScene ?? "",
            FixedFps = options.FixedFps > 0 ? options.FixedFps : tree.PhysicsTicksPerSecond,
            Seed = GameRandom.Seed,
            Engine = EngineInfo.Version,
            Commit = EngineInfo.Commit,
        };
        var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read); // disk-io: writes the recording the developer named
        var recorder = new InputRecorder(file, header);
        tree.Input.DeviceRecorder = recorder;
        Log.Info($"[Input] Recording input to {Path.GetFullPath(path)}.");
        return new InputRun(tree, recorder, path, null);
    }

    /// <summary>
    /// Once per update while the game is on screen (not loading), before the tree ticks: the first call starts the
    /// tick count, and a replay pushes the events due.
    /// </summary>
    public void Update()
    {
        var input = _tree.Input;
        input.StartInputClock();
        _replay?.Advance(_tree, input.InputTick);
        if (_recorder is not null && ++_updates % FlushEveryUpdates == 0)
            _recorder.Flush(); // a crash keeps all but the last two seconds
    }

    public void Dispose()
    {
        var input = _tree.Input;
        if (_recorder is not null)
        {
            if (ReferenceEquals(input.DeviceRecorder, _recorder))
                input.DeviceRecorder = null;
            Log.Info($"[Input] Recorded {_recorder.Count} events to {Path.GetFullPath(_recordPath!)}.");
            _recorder.Dispose();
        }

        if (_replay is not null)
            input.DevicesIgnored = false;
    }
}
