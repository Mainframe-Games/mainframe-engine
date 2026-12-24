using System.Buffers;
using System.Numerics;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// <c>--watch-out</c> for <see cref="GameHost"/>: writes named values of the running scene once per update, and the
/// run's events (scene changes, sounds started, saves written), as JSON Lines. <c>mfe upgrade baseline</c> records a
/// game with it on 1.x and compares a later run against the file (docs/upgrade/2.0/sameness.md).
/// </summary>
/// <remarks>
/// The values are the ones <c>--watch &lt;file&gt;</c> names (<c>{"watch":[{"node":"Player","values":["position","Health"]}]}</c>:
/// paths from the root of the current scene; <c>position</c> and <c>rotation</c> are the global ones, any other name a value of a component). Without a file: the global position and rotation of every body of the scene's entities
/// that can move. An entry
/// may say which <c>entity</c> stands for the path (<see cref="WatchedEntities"/>). A line is written before the
/// tick it is keyed by runs, so it holds the state the step before left. It is a development run: it allocates.
/// </remarks>
internal sealed class WatchRun : IDisposable
{
    internal const int Format = 1;
    private const int FlushEveryUpdates = 120;

    private readonly SceneTree _tree;
    private readonly Stream _file;
    private readonly ArrayBufferWriter<byte> _line = new(1024);
    private readonly Utf8JsonWriter _json;
    private readonly List<(string Node, string? Entity, string[] Values)>? _watch;
    private readonly List<(long Tick, string Kind, string Name)> _events = [];
    private readonly AudioServer? _audio;
    private readonly SaveServer? _saves;
    private SceneEntities? _scene;
    private WatchedEntities? _entities;
    private int _updates;

    private WatchRun(SceneTree tree, Stream file, List<(string, string?, string[])>? watch)
    {
        _tree = tree;
        _file = file;
        _watch = watch;
        _json = new Utf8JsonWriter(_line);
        _audio = tree.Servers.Get<AudioServer>();
        _saves = tree.Servers.Get<SaveServer>();
        if (_audio is not null)
            _audio.PlayStarted += OnPlayStarted;
        if (_saves is not null)
            _saves.Saved += OnSaved;
    }

    /// <summary>
    /// Opens the file <paramref name="options"/> ask for and writes its header; null without <c>--watch-out</c>. Throws
    /// <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/> or <see cref="InvalidDataException"/> when
    /// a file cannot be written or read.
    /// </summary>
    public static WatchRun? For(GameHostOptions options, ProjectSettings settings, SceneTree tree, string device)
    {
        if (options.WatchOutPath is not { } path)
            return null;
        var watch = options.WatchPath is { } list ? ReadWatchList(list) : null;
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read); // disk-io: writes the watch file the developer named
        var run = new WatchRun(tree, file, watch);
        var json = run._json;
        json.WriteStartObject();
        json.WriteNumber("format", Format);
        json.WriteString("project", settings.Name);
        json.WriteString("scene", options.Scene ?? settings.MainScene ?? "");
        json.WriteNumber("fixedFps", options.FixedFps > 0 ? options.FixedFps : tree.PhysicsTicksPerSecond);
        json.WriteNumber("seed", GameRandom.Seed);
        json.WriteString("engine", EngineInfo.Version);
        json.WriteString("device", device);
        json.WriteEndObject();
        run.EndLine();
        Log.Info($"[Watch] Writing watched values to {Path.GetFullPath(path)}.");
        return run;
    }

    private static List<(string, string?, string[])> ReadWatchList(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path)); // disk-io: the watch list the developer named
            var watch = new List<(string, string?, string[])>();
            foreach (var entry in document.RootElement.GetProperty("watch").EnumerateArray())
            {
                var values = new List<string>();
                foreach (var value in entry.GetProperty("values").EnumerateArray())
                    values.Add(value.GetString() ?? "");
                watch.Add((entry.GetProperty("node").GetString() ?? "", entry.TryGetProperty("entity", out var entity) ? entity.GetString() : null, values.ToArray()));
            }

            return watch;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"--watch {path}: {e.Message}", e);
        }
    }

    /// <summary>Once per update while the game is on screen, before the tree ticks.</summary>
    public void Update()
    {
        var tick = _tree.Input.InputTick;
        var scene = _tree.CurrentSceneEntities;
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            if (scene is not null)
                _events.Add((tick, "scene", _tree.CurrentScenePath ?? ""));
        }

        foreach (var (at, kind, name) in _events)
        {
            _json.WriteStartObject();
            _json.WriteNumber("tick", kind == "save" ? tick : at);
            _json.WriteString("event", kind);
            _json.WriteString("name", name);
            _json.WriteEndObject();
            EndLine();
        }

        _events.Clear();
        _json.WriteStartObject();
        _json.WriteNumber("tick", tick);
        _json.WriteStartObject("values");
        if (scene is not null)
        {
            if (_entities?.Scene != scene)
                _entities = new WatchedEntities(_tree.World, scene);
            if (_watch is null)
                _entities.WriteBodies(_json);
            foreach (var (node, entity, values) in _watch ?? [])
                _entities.Write(_json, node, entity, values);
        }

        _json.WriteEndObject();
        _json.WriteEndObject();
        EndLine();
        if (++_updates % FlushEveryUpdates == 0)
            _file.Flush();
    }

    private void EndLine()
    {
        _json.Flush();
        _file.Write(_line.WrittenSpan);
        _file.WriteByte((byte)'\n');
        _line.Clear();
        _json.Reset();
    }

    private void OnPlayStarted(AudioStream stream) =>
        _events.Add((_tree.Input.InputTick, "sound", stream.ResourcePath ?? stream.File ?? stream.GetType().Name));

    // A save is written by a worker, so the update it finishes on differs between runs: its tick is the line's.
    private void OnSaved(SaveResult result) => _events.Add((0, "save", result.Slot));

    public void Dispose()
    {
        if (_audio is not null)
            _audio.PlayStarted -= OnPlayStarted;
        if (_saves is not null)
            _saves.Saved -= OnSaved;
        _json.Dispose();
        _file.Dispose();
    }
}
