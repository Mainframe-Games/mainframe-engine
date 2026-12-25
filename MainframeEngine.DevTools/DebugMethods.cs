using System.Globalization;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>The answer to a request: what writes its result, once <paramref name="IsReady"/> (asked each frame; null for at once).</summary>
internal readonly record struct DebugReply(Action<Utf8JsonWriter> Write, Func<bool>? IsReady = null);

/// <summary>What a method can be asked for. <paramref name="Parameters"/> are in the order that <c>mfe debug</c> takes them, those with a <c>?</c> may be left out.</summary>
internal sealed record DebugMethod(string Name, string[] Parameters, string Summary, Func<DebugParams, DebugReply> Call);

/// <summary>A developer tool with methods of its own.</summary>
internal interface IDebugMethods
{
    /// <summary>They can be called while the tool is closed.</summary>
    IReadOnlyList<DebugMethod> DebugMethods { get; }
}

/// <summary>The methods of the debug link (docs/tools/debug-link.md#methods). All of them run on the main thread, before a frame.</summary>
internal sealed class DebugMethods : IDisposable
{
    private const int MaxSteps = 100_000;

    // Temporal effects still show the past after something was moved in a held game.
    private const int FramesToSettle = 16;

    private readonly DebugTarget _target;
    private readonly SceneTree _tree;
    private readonly DebugMethod[] _methods;
    private readonly LogTail _log = new();
    private readonly List<InputReplay> _input = [];
    private StateHash? _hash;

    public DebugMethods(DebugTarget target)
    {
        (_target, _tree) = (target, target.Tree);
        Watches = new DebugWatches(_tree);
        _methods =
        [
            new("rpc.methods", [], "Lists the methods.", _ => new(WriteMethods)),
            new("run.status", [], "The tick, the scene, whether the game is held.", _ => new(WriteStatus)),
            new("run.pause", [], "Holds the game where it is. Frames are still drawn.", _ => Hold(0)),
            new("run.resume", [], "Lets it go on.", _ => Resume()),
            new("run.step", ["ticks?"], "Holds the game after this many more fixed steps (1), and answers when they ran.", p => Hold(p.Integer("ticks", 1, 1, MaxSteps))),
            new("run.timeScale", ["scale"], "The speed of the game's time.", SetTimeScale),
            new("run.quit", ["code?"], "Ends the run after this frame.", Quit),
            new("inspect.find", ["name?", "component?", "limit?"], "Entities by a part of their name, or by a component (100 at most, unless limit says so).", Find),
            new("inspect.get", ["target", "component?"], "An entity's place and the fields of its components, or of one.", Get),
            new("inspect.set", ["target", "field", "value"], "Gives a field (Component.Field) a value, written as in a scene file.", Set),
            new("ecs.archetypes", ["limit?"], "The kinds of entities: each set of components, with how many have it.", p => EcsMethods.Archetypes(World, p)),
            new("ecs.query", ["with", "without?", "limit?"], "Entities that have all of some components, with the values of these (20 at most, unless limit says so).", p => EcsMethods.Query(World, p)),
            new("ecs.systems", ["name?", "schedule?", "component?"], "Systems in the order they run in, with what they touch, how many entities they visit and their time per frame.", p => EcsMethods.Systems(World, _tree.Schedules, p)),
            new("input.send", ["events"], "Input events, as the lines of an .mfinput file. Their \"tick\" counts from the next step.", Send),
            new("capture.screenshot", ["path?"], "Saves the next frame as a PNG (of a held game a later one, so that what was changed has settled), and answers when it is there.", Screenshot),
            new("log.tail", ["since?", "level?", "limit?"], "The log after an entry's number, from a level on (the last 50).", p => _log.Read(p)),
            new("profiler.summary", ["frames?"], "Frame times and the slowest scopes of the last frames (300).", Summary),
            new("state.hash", [], "A hash of every component, as input recordings have for each tick.", Hash),
            new("reload.assets", [], "Applies every changed file of the game's source folders now, and says what came of each since the last call.", _ => ReloadAssets()),
            new("reload.code", [], "Builds the game's code and lets it take over in the running game; answers with what it did, or the compiler's errors.", _ => ReloadCode()),
            new("report.snapshot", [], "The run report as it is now.", _ => Report()),
            new("watch.start", ["target", "fields"], "Sends the values of an entity's fields when they change, ten times a second at most.", (p) => Watches.Start(p)),
            new("watch.stop", ["watch"], "Ends a watch. So does closing the connection.", p => Watches.Stop(p)),
            .. (_tree.Studio ??= StudioLink.Create(_tree)) is IDebugMethods studio ? studio.DebugMethods : [],
        ];
    }

    public DebugWatches Watches { get; }

    public DebugReply Call(DebugRequest request)
    {
        var method = Array.Find(_methods, m => m.Name == request.Method)
            ?? throw new DebugException(DebugException.NoSuchMethod, request.Method.StartsWith("music.", StringComparison.Ordinal) && !StudioLink.IsAvailable
                ? "This build of the game has no Studio; mfe add studio adds it."
                : $"There is no method '{request.Method}'; rpc.methods lists them.");
        return method.Call(new DebugParams(request, method.Parameters));
    }

    /// <summary>The events that clients sent for the step about to run.</summary>
    public void SendInput()
    {
        if (_input.Count == 0)
            return;
        var tick = _tree.Input.InputTick;
        foreach (var events in _input)
            events.Advance(_tree, tick, _tree.Input.DeviceRecorder);
        _input.RemoveAll(static events => events.IsFinished);
    }

    private World World => _tree.WorldOrNull ?? throw new DebugException(DebugException.Failed, "The game has no world yet.");

    private DebugReply Hold(int steps)
    {
        if (steps > 0 && _tree.IsLoading)
            throw new DebugException(DebugException.Failed, "The scene is still loading; nothing steps yet.");
        _tree.Hold(steps);
        return steps == 0 ? new(WriteStatus) : new(WriteStatus, () => _tree.HeldSteps == 0);
    }

    private DebugReply Resume()
    {
        _tree.Release();
        return new(WriteStatus);
    }

    private DebugReply ReloadAssets()
    {
        if (_target.Assets is not AssetHotReload assets)
            throw new DebugException(DebugException.Failed, "Nothing to reload: no assembly of the game names its source folder (MainframeContentSource, docs/assets/hot-reload.md).");
        assets.ReloadAll();
        return new(
            json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("files");
                foreach (var reload in assets.TakeResults())
                {
                    json.WriteStartObject();
                    json.WriteString("path", reload.Path);
                    json.WriteString(reload.Failed ? "error" : "effect", reload.Effect);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            },
            () => !assets.IsBuilding);
    }

    private DebugReply ReloadCode()
    {
        var code = (CodeHotReload)_target.Code!;
        code.Reload();
        return new(
            json =>
            {
                json.WriteStartObject();
                json.WriteString(code.Last.Failed ? "error" : "effect", code.Last.Message);
                json.WriteStartArray("notes");
                foreach (var note in code.Last.Notes)
                    json.WriteStringValue(note);
                json.WriteEndArray();
                json.WriteEndObject();
            },
            () => !code.IsBusy);
    }

    private DebugReply SetTimeScale(DebugParams p)
    {
        _tree.TimeScale = p.Number("scale", 0f, 100f);
        return new(WriteStatus);
    }

    private DebugReply Quit(DebugParams p)
    {
        var code = p.Integer("code", 0, 0, 255);
        _target.Quit((ExitCode)code);
        return new(WriteStatus);
    }

    private DebugReply Find(DebugParams p)
    {
        var world = World;
        var name = p.OptionalText("name");
        var component = p.OptionalText("component");
        var limit = p.Integer("limit", 100, 1, 100_000);
        if (component is not null)
            EntityJson.EnsureComponent(world, component);
        return new(json => EntityJson.WriteFound(json, world, name, component, limit));
    }

    private DebugReply Get(DebugParams p)
    {
        var (world, component) = (World, p.OptionalText("component"));
        var entity = EntityJson.Resolve(world, p.Text("target"));
        return new(json => EntityJson.Write(json, world, entity, component is null ? null : [component]));
    }

    private DebugReply Set(DebugParams p)
    {
        var world = World;
        var entity = EntityJson.Resolve(world, p.Text("target"));
        var (schema, field) = EntityJson.Field(world, entity, p.Text("field"));
        EntityJson.Set(world, entity, schema, field, p.Value("value"));
        return new(json => EntityJson.Write(json, world, entity, [schema.Name]));
    }

    private DebugReply Send(DebugParams p)
    {
        var events = p.Value("events");
        if (events.ValueKind != JsonValueKind.Array)
            throw DebugException.Params("\"events\" is a list, as [{\"action\": \"jump\", \"hold\": 6}].");
        EnsureActions(events);
        _tree.Input.StartInputClock();
        var tick = _tree.Input.InputTick;
        var input = InputReplay.OfEvents(events, tick);
        _input.Add(input);
        return new(json =>
        {
            json.WriteStartObject();
            json.WriteNumber("events", input.Count);
            json.WriteNumber("fromTick", tick);
            json.WriteNumber("toTick", input.LastTick);
            json.WriteEndObject();
        });
    }

    // A recording passes over an action that the game no longer has; someone who names one now has mistyped it.
    private void EnsureActions(JsonElement events)
    {
        foreach (var e in events.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String
                && !_tree.Input.Map.HasAction(action.GetString()!))
                throw DebugException.Params($"The game has no input action '{action.GetString()}'. It has: {string.Join(", ", _tree.Input.Map.Actions.Select(static a => a.Name))}.");
        }
    }

    private DebugReply Screenshot(DebugParams p)
    {
        if (_target.Capture is not { } capture)
            throw new DebugException(DebugException.Failed, "A --headless run has no picture.");
        var tick = _tree.Input.InputTick;
        var path = Path.GetFullPath(p.OptionalText("path") ?? Path.Combine(
            _target.Options.ScreenshotDirectory, string.Create(CultureInfo.InvariantCulture, $"tick-{Math.Max(0, tick):000000}.png")));
        var (saved, width, height, problem) = (false, 0, 0, (string?)null);
        var wait = _tree.IsHeld ? FramesToSettle : 0;
        if (wait == 0)
            Capture();
        return new(
            json =>
            {
                if (problem is not null)
                    throw new DebugException(DebugException.Failed, $"{path} was not saved: {problem}");
                json.WriteStartObject();
                json.WriteString("path", path);
                json.WriteNumber("width", width);
                json.WriteNumber("height", height);
                json.WriteNumber("tick", tick);
                json.WriteEndObject();
            },
            () =>
            {
                if (wait > 0 && --wait == 0)
                    Capture();
                return saved;
            });

        void Capture() => capture(path, (w, h, error) => (saved, width, height, problem) = (true, w, h, error));
    }

    private static DebugReply Summary(DebugParams p)
    {
        var frames = p.Integer("frames", 300, 1, 100_000);
        var timings = RunFrames.SummarizeLast(Profiler.Snapshot, frames)
            ?? throw new DebugException(DebugException.Failed, "The profiler has no frames yet.");
        return new(json => JsonElement.Parse(timings).WriteTo(json));
    }

    private DebugReply Hash(DebugParams p)
    {
        var world = World;
        if (_hash is null || !ReferenceEquals(_hash.World, world))
            _hash = new StateHash(world);
        var hash = InputRun.HashOf(_hash);
        return new(json =>
        {
            json.WriteStartObject();
            json.WriteNumber("tick", _tree.Input.InputTick);
            json.WriteString("hash", hash);
            json.WriteEndObject();
        });
    }

    private static DebugReply Report()
    {
        var report = RunSession.Current?.Snapshot() ?? throw new DebugException(DebugException.Failed, "The run has no report (start it with --report, as mfe run does).");
        // Parsed: the file is indented, and a message must be one line.
        return new(json => JsonElement.Parse(report).WriteTo(json));
    }

    private void WriteStatus(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteNumber("tick", _tree.Input.InputTick);
        json.WriteBoolean("held", _tree.IsHeld);
        json.WriteBoolean("loading", _tree.IsLoading);
        json.WriteBoolean("gamePaused", _tree.Paused);
        json.WriteNumber("timeScale", _tree.TimeScale);
        json.WriteNumber("ticksPerSecond", _tree.PhysicsTicksPerSecond);
        json.WriteString("scene", _tree.CurrentScenePath);
        json.WriteNumber("entities", _tree.WorldOrNull?.EntityCount ?? 0);
        json.WriteEndObject();
    }

    private void WriteMethods(Utf8JsonWriter json)
    {
        json.WriteStartArray();
        foreach (var method in _methods)
        {
            json.WriteStartObject();
            json.WriteString("name", method.Name);
            json.WriteStartArray("parameters");
            foreach (var parameter in method.Parameters)
                json.WriteStringValue(parameter);
            json.WriteEndArray();
            json.WriteString("summary", method.Summary);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    public void Dispose() => _log.Dispose();
}
