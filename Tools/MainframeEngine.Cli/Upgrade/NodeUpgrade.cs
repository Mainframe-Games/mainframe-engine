using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Serialization;
using MainframeEngine.Upgrade;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>A scene of nodes that is one of entities now.</summary>
/// <param name="Path">Its path in the project.</param>
/// <param name="Uid">Its UID.</param>
/// <param name="Entities">The scene, without what only its file says.</param>
/// <param name="Parts">What the game's nodes add to the file, and which entity each node became.</param>
internal sealed record ConvertedScene(string Path, string? Uid, EntityScene Entities, GameSceneParts Parts);

/// <summary>
/// The step from nodes to entities of <c>mfe upgrade --to 2.0</c> (issue #433, docs/upgrade/2.0/converting.md): scenes, then code. <see cref="Plan"/> only reads. With
/// <see cref="Problems"/> nothing is applied, so that a game is wholly on one side or the other.
/// </summary>
internal sealed class NodeUpgrade
{
    /// <summary>Which entity each node of a scene became.</summary>
    public const string MapFileName = "upgrade-map.json";

    private readonly List<ConvertedScene> _scenes = [];
    private readonly SortedSet<string> _notes = new(StringComparer.Ordinal);
    private CodeScaffold? _code;
    private bool _dropAutoloads;

    /// <summary>What no component can hold. Such a node has to be changed in the scene first.</summary>
    public List<string> Problems { get; } = [];

    public IReadOnlyList<WorkItem> Work => _code?.Work ?? [];

    public bool IsEmpty => _scenes.Count == 0 && _code is not { Files.Count: > 0 } && Problems.Count == 0 && !_dropAutoloads;

    public static NodeUpgrade Plan(string root)
    {
        var made = new NodeUpgrade();
        using var project = MfeProject.Open(root, upgradesAutoloads: true);
        var code = GameCode.Read(root, ProjectUpgrade.Walk(root).Where(static file => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal));
        using (var types = new GameTypes(code.SceneTypes()))
        {
            foreach (var file in SceneCommands.NodeScenes(root))
                made.Convert(AssetDatabase.Current.ToProjectPath(file));
            made._notes.UnionWith(types.Notes);
        }

        var autoloads = Autoloads(root);
        if (made.Problems.Count > 0)
            return made;
        made._code = CodeScaffold.Make(code, root, [.. made._scenes.SelectMany(static scene => scene.Parts.Groups).Distinct()], autoloads, made.EngineSystems());
        made._dropAutoloads = autoloads.Count > 0 && made._code.Files.Keys.Any(static file => Path.GetFileName(file) == CodeScaffold.SetupClass + ".cs");
        return made;
    }

    private void Convert(string path)
    {
        var parts = new GameSceneParts();
        try
        {
            var scene = NodeSceneConverter.Convert(NodeScene.Load(path, out var uid), parts, out var problems, out _);
            Problems.AddRange(problems.Select(problem => $"{path}: {problem}"));
            if (scene is null)
                return;
            parts.AddTo(scene.ToJson(uid)); // for its notes, and to fail before anything is written
            _scenes.Add(new ConvertedScene(path, uid, scene, parts));
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or FileNotFoundException or NotSupportedException)
        {
            Problems.Add($"{path}: {e.Message}");
        }
    }

    // A game adds these itself, where it needs them.
    private List<string> EngineSystems()
    {
        var used = _scenes.SelectMany(static scene => scene.Entities.Prefab.Parts).SelectMany(static part => part.Ids).Select(static id => Ecs.ComponentRegistry.Info(id).Type.Name).ToHashSet(StringComparer.Ordinal);
        var systems = new List<string>();
        if (used.Contains(nameof(Ecs.Countdown)))
            systems.Add(nameof(Ecs.Countdowns));
        if (used.Contains(nameof(Ecs.PathFollower3D)) || used.Contains(nameof(Ecs.PathFollower2D)))
            systems.Add(nameof(Ecs.PathFollowers));
        return systems;
    }

    private static List<Autoload> Autoloads(string root)
    {
        var file = (JsonObject)JsonNode.Parse(File.ReadAllBytes(Path.Combine(root, ProjectSettings.FileName)), documentOptions: SceneFormat.ReadOptions)!;
        return
        [
            .. (file["autoloads"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(static it => new Autoload((string?)it["name"] ?? "", (string?)it["type"], (string?)it["scene"], (bool?)it["enabled"] ?? true)),
        ];
    }

    public void Apply(string root)
    {
        using var project = MfeProject.Open(root, upgradesAutoloads: true);
        foreach (var scene in _scenes)
        {
            scene.Entities.Uid = scene.Uid;
            scene.Entities.Save(scene.Path);
            var file = MfeProject.Absolute(scene.Path);
            File.WriteAllBytes(file, scene.Parts.AddTo(File.ReadAllBytes(file)));
        }

        foreach (var (path, text) in _code!.Files)
            File.WriteAllText(Path.Combine(root, path), text);
        if (_dropAutoloads)
        {
            var path = Path.Combine(root, ProjectSettings.FileName);
            var file = (JsonObject)JsonNode.Parse(File.ReadAllBytes(path), documentOptions: SceneFormat.ReadOptions)!;
            file.Remove("autoloads");
            File.WriteAllBytes(path, FileFormats.Write(FileFormats.Project, file));
        }

        if (_scenes.Count == 0)
            return;
        WriteMap(Path.Combine(root, MapFileName));
        NameWatched(Path.Combine(root, "upgrade", "watch.json"));
    }

    private void WriteMap(string path)
    {
        // Scenes of an earlier run stay in it.
        var scenes = ReadMap(path);
        foreach (var scene in _scenes)
            scenes[scene.Path] = scene.Parts.Map;
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, SceneFormat.WriteOptions))
        {
            json.WriteStartObject();
            json.WriteNumber("format", 1);
            json.WriteStartObject("scenes");
            foreach (var (scene, map) in scenes)
            {
                json.WriteStartObject(scene);
                foreach (var (node, entity) in map)
                    json.WriteString(node, entity);
                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        File.WriteAllBytes(path, stream.ToArray());
    }

    /// <summary>The entity of each node, by scene; empty without a map.</summary>
    public static SortedDictionary<string, SortedDictionary<string, string?>> ReadMap(string path)
    {
        var scenes = new SortedDictionary<string, SortedDictionary<string, string?>>(StringComparer.Ordinal);
        if (!File.Exists(path))
            return scenes;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var scene in document.RootElement.GetProperty("scenes").EnumerateObject())
        {
            var map = scenes[scene.Name] = new SortedDictionary<string, string?>(StringComparer.Ordinal);
            foreach (var node in scene.Value.EnumerateObject())
                map[node.Name] = node.Value.GetString();
        }

        return scenes;
    }

    // The watch list has node paths. An entity that is called otherwise is written beside its own.
    private void NameWatched(string path)
    {
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllBytes(path), documentOptions: SceneFormat.ReadOptions) is not JsonObject file || file["watch"] is not JsonArray watch)
            return;
        var changed = false;
        foreach (var entry in watch.OfType<JsonObject>())
        {
            if (entry["entity"] is not null || (string?)entry["node"] is not { } node)
                continue;
            var ids = _scenes.Select(scene => scene.Parts.Map.GetValueOrDefault(node)).OfType<string>().Distinct().ToArray();
            if (ids is not [var id] || id == node)
                continue;
            entry.Insert(1, "entity", id);
            changed = true;
        }

        if (changed)
            File.WriteAllBytes(path, FileFormats.Write(FileFormats.Scene, file)); // short arrays on one line, as in scenes
    }

    /// <summary>The scenes, the code and the worklist, in the report.</summary>
    public void Write(Utf8JsonWriter json)
    {
        json.WriteString("to", "2.0");
        json.WriteStartArray("scenes");
        foreach (var scene in _scenes)
        {
            json.WriteStartObject();
            json.WriteString("path", scene.Path);
            json.WriteNumber("entities", scene.Entities.Prefab.Count);
            ProjectUpgrade.WriteStrings(json, "notes", scene.Parts.Notes);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        ProjectUpgrade.WriteStrings(json, "problems", Problems);
        ProjectUpgrade.WriteStrings(json, "notes", _notes);
        ProjectUpgrade.WriteStrings(json, "codeFiles", _code?.Files.Keys ?? Enumerable.Empty<string>());
        json.WriteStartArray("worklist");
        foreach (var item in Work)
        {
            json.WriteStartObject();
            json.WriteString("type", item.Type);
            json.WriteString("file", item.File);
            json.WriteString("became", item.Became);
            if (item.Base is not null)
                json.WriteString("base", item.Base);
            foreach (var (name, values) in ((string, IReadOnlyList<string>)[])
                [("callbacks", item.Callbacks), ("signals", item.Signals), ("groups", item.Groups), ("paths", item.Paths), ("notes", item.Notes), ("guide", item.Guide)])
            {
                if (values.Count > 0)
                    ProjectUpgrade.WriteStrings(json, name, values);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private const int MostOfNote = 240;

    public void WriteText(TextWriter output, bool applied)
    {
        foreach (var scene in _scenes)
        {
            output.WriteLine($"{scene.Path}: {scene.Entities.Prefab.Count} entities");
            foreach (var note in scene.Parts.Notes)
                output.WriteLine($"  {(note.Length <= MostOfNote ? note : note[..MostOfNote] + "… (all of it is in the report)")}");
        }

        foreach (var note in _notes)
            output.WriteLine($"note: {note}");
        if (Work.Count > 0)
            output.WriteLine("To port by hand (docs/upgrade/2.0/patterns.md):");
        foreach (var item in Work)
        {
            output.WriteLine($"  {item.File}: {item.Type} -> {item.Became}{(item.Callbacks.Count > 0 ? $", {string.Join(", ", item.Callbacks)}" : "")}{(item.Guide.Count > 0 ? $" ({string.Join(", ", item.Guide)})" : "")}");
            foreach (var note in item.Notes)
                output.WriteLine($"    {note}");
        }

        if (IsEmpty)
            output.WriteLine("No scenes of nodes and no node classes.");
        else if (applied)
            output.WriteLine($"{_scenes.Count} scene(s) and {_code!.Files.Count} code file(s) written, {MapFileName} and {ProjectUpgrade.ReportFileName} too. Next: build, port the worklist, 'mfe upgrade verify'.");
    }
}
