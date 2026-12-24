using System.Globalization;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// <c>--seed</c>, <c>--record-input</c>, <c>--replay-input</c> and <c>--state-at</c> for <see cref="GameHost"/> and
/// <see cref="HeadlessHost"/>: seeds <see cref="GameRandom"/>, then records the devices to an <c>.mfinput</c> file or
/// replays one, keyed by the fixed ticks since the start scene entered, and hashes the game's state each tick
/// (docs/input/input-replay.md).
/// </summary>
internal sealed class InputRun : IDisposable
{
    private const int FlushEveryUpdates = 120;

    private readonly SceneTree _tree;
    private readonly InputRecorder? _recorder;
    private readonly InputReplay? _replay;
    private readonly string? _recordPath;
    private readonly RunReplay? _compared;
    private readonly bool _recordsHashes;
    private readonly long _stateAt;
    private readonly string? _statePath;
    private StateHash? _hash;
    private long _hashedTick = -1;
    private int _updates;

    private InputRun(SceneTree tree, GameHostOptions options, InputReplay? replay, InputRecorder? recorder)
    {
        _tree = tree;
        _recorder = recorder;
        _recordPath = options.RecordInputPath;
        _recordsHashes = recorder is not null && options.FixedFps > 0;
        _stateAt = options.StateAt;
        _statePath = options.StateOutPath;
        _replay = replay;
        if (replay is { Hashes.Count: > 0 })
            _compared = new RunReplay { File = Path.GetFullPath(options.ReplayInputPath!) };
    }

    /// <summary>
    /// Seeds the run and opens the files <paramref name="options"/> ask for; null when they ask for
    /// none. Throws <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/> or
    /// <see cref="InvalidDataException"/> when one cannot be written or read.
    /// </summary>
    public static InputRun? For(GameHostOptions options, ProjectSettings settings, SceneTree tree)
    {
        if (options.Seed is { } seed)
            GameRandom.Seed = seed;
        Log.Info($"[GameHost] Random seed {GameRandom.Seed} (--seed {GameRandom.Seed} repeats it).");

        InputReplay? replay = null;
        if (options.ReplayInputPath is { } replayPath)
        {
            replay = options.Replay ?? InputReplay.Load(replayPath);
            replay.Rewind();
            tree.Input.DevicesIgnored = true;
            Log.Info($"[Input] Replaying {replay.Count} events and {replay.Hashes.Count} state hashes from {Path.GetFullPath(replayPath)} (to tick {replay.LastTick}); devices are ignored.");
        }

        var recorder = options.RecordInputPath is { } path ? Recorder(path, options, settings, tree) : null;
        if (replay is null && recorder is null && options.StateOutPath is null)
            return null;
        if (replay is null)
            tree.Input.DeviceRecorder = recorder; // a replay hands over its own events
        var run = new InputRun(tree, options, replay, recorder);
        if (run._compared is { } compared)
            RunSession.Current?.Replays(compared);
        return run;
    }

    private static InputRecorder Recorder(string path, GameHostOptions options, ProjectSettings settings, SceneTree tree)
    {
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
        Log.Info($"[Input] Recording input to {Path.GetFullPath(path)}{(options.FixedFps > 0 ? "" : " (without state hashes: they need --fixed-fps)")}.");
        return new InputRecorder(file, header);
    }

    /// <summary>
    /// Once per update while the game is on screen (not loading), before the tree ticks: the first call starts the
    /// tick count, a recording or replay hashes the state, and a replay pushes the events due. True ends the run: <c>--state-out</c> is written.
    /// </summary>
    public bool Update()
    {
        var input = _tree.Input;
        input.StartInputClock();
        var tick = input.InputTick;
        if (tick != _hashedTick) // an update without a step hashes nothing: a tick has one hash
        {
            _hashedTick = tick;
            if (_statePath is not null && tick >= _stateAt)
            {
                WriteState(_statePath, tick);
                return true;
            }

            HashState(tick);
        }

        _replay?.Advance(_tree, tick, _recorder);
        if (_recorder is not null && ++_updates % FlushEveryUpdates == 0)
            _recorder.Flush(); // a crash keeps all but the last two seconds
        return false;
    }

    private void HashState(long tick)
    {
        var expected = 0ul;
        var compares = _compared is { DivergedAt: null } && _replay!.Hashes.TryGetValue(tick, out expected);
        if ((!_recordsHashes && !compares) || _tree.WorldOrNull is not { } world)
            return;
        ulong hash;
        using (EngineMarkers.StateHash.Auto())
        {
            if (_hash is null || !ReferenceEquals(_hash.World, world))
                _hash = new StateHash(world);
            hash = Compute(_hash);
        }

        if (_recordsHashes)
            _recorder!.RecordHash(tick, hash);
        if (!compares)
            return;
        _compared!.Hashes++;
        if (hash == expected)
            return;
        (_compared.DivergedAt, _compared.Expected, _compared.Actual) = (tick, Text(expected), Text(hash));
        var detail = string.Create(CultureInfo.InvariantCulture, $"The replay is not the recorded run from tick {tick} on: the state before that step has the hash {Text(hash)}, not {Text(expected)}.");
        RunSession.Current?.Diverged(detail);
        Log.Warning($"[Input] {detail} The game changed since the recording, or something in it does not repeat: 'mfe replay bisect' finds what.");
    }

    private void WriteState(string path, long tick)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read); // disk-io: writes the state file the developer named
        StateDump.Write(_tree.World, file);
        Log.Info($"[Input] Wrote the state before tick {tick} to {Path.GetFullPath(path)}.");
    }

    /// <summary>The hash that recordings have for a tick, as text.</summary>
    internal static string HashOf(StateHash state) => Text(Compute(state));

    private static ulong Compute(StateHash state) => XxHash64.Round(state.Compute(), StateHash.OfRandom());

    private static string Text(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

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
        if (_compared is { DivergedAt: null })
            Log.Info($"[Input] The replay did the same as the recording: {_compared.Hashes} state hashes match.");
    }
}
