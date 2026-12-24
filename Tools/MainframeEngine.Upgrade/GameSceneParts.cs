using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.Upgrade;

/// <summary>
/// What a scene with nodes of a game has beside the engine's components. The types are not in this process, so <see cref="AddTo"/> writes them into the JSON of the converted scene: a component
/// for each class of the game, a tag for each group, and the drawings.
/// </summary>
internal sealed class GameSceneParts
{
    private readonly List<Node> _nodes = [];
    private readonly Dictionary<Node, string> _ids = [];
    private readonly OrderedDictionary<string, bool> _notes = new(StringComparer.Ordinal); // a set in order: AddTo may run twice

    /// <summary>What is to be done by hand, by node.</summary>
    public OrderedDictionary<string, bool>.KeyCollection Notes => _notes.Keys;

    public void Note(string text) => _notes.TryAdd(text, true);

    /// <summary>The id of the entity that each node became, by the node's path from the root; null for one that has none.</summary>
    public SortedDictionary<string, string?> Map { get; } = new(StringComparer.Ordinal);

    /// <summary>The groups that nodes of the scene are in.</summary>
    public IEnumerable<string> Groups => _nodes.SelectMany(static node => node.Groups).Distinct(StringComparer.Ordinal);

    /// <summary>The tag that stands for a group.</summary>
    public static string TagOf(string group)
    {
        var name = string.Concat(group.Split([' ', '-', '_', '.', '/', ':'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static word => string.Concat(word.Where(char.IsLetterOrDigit)))
            .Where(static word => word.Length > 0)
            .Select(static word => char.ToUpperInvariant(word[0]) + word[1..]));
        return $"{(name.Length == 0 || char.IsDigit(name[0]) ? "In" : "")}{name}Group";
    }

    public void Add(Node node) => _nodes.Add(node);

    /// <summary>Takes down what the entities of the nodes are called.</summary>
    public void Name(Node root, Dictionary<Node, Entity> entities, Dictionary<string, Entity> ids)
    {
        var names = new Dictionary<Entity, string>();
        foreach (var (id, entity) in ids)
            names.TryAdd(entity, id);
        Follow(root);

        void Follow(Node node)
        {
            var id = entities.TryGetValue(node, out var entity) ? names.GetValueOrDefault(entity) : null;
            if (id is not null)
                _ids[node] = id;
            Map[root.GetPathTo(node).Path] = id;
            foreach (var child in node.Children)
                Follow(child);
        }
    }

    /// <summary>Writes what the game's nodes have into the file of the scene.</summary>
    public byte[] AddTo(ReadOnlyMemory<byte> scene)
    {
        if (_nodes.Count == 0)
            return scene.ToArray();
        var file = (JsonObject)JsonNode.Parse(scene.Span)!;
        var entities = file["entities"]!.AsArray().OfType<JsonObject>().Where(static it => it["id"] is not null).ToDictionary(static it => (string)it["id"]!, StringComparer.Ordinal);
        var resources = new Resources(file);
        foreach (var node in _nodes)
        {
            var components = ComponentsOf(entities, _ids[node]);
            foreach (var group in node.Groups)
                components[TagOf(group)] = new JsonObject();
            foreach (var type in node.GameType?.Line ?? [])
            {
                var values = new JsonObject();
                foreach (var export in type.Exports)
                {
                    if (node.GameValues.TryGetValue(export.Name, out var value) && ValueOf(node, export, value, resources) is { } json)
                        values[export.Name] = json;
                }

                if (!type.Draws)
                    components[type.Component] = values;
                else if (components["Drawing"] is JsonObject drawing)
                    drawing["Picture"] = new JsonObject { ["res"] = resources.Add(type.Component, values) };
            }

            var sorted = components.OrderBy(static it => it.Key, StringComparer.Ordinal).ToArray();
            components.Clear();
            foreach (var (name, value) in sorted)
                components[name] = value;
        }

        using var written = new MemoryStream();
        using (var json = new Utf8JsonWriter(written, SceneFormat.CompactWriteOptions))
            file.WriteTo(json);
        return SceneFormat.FormatJson(written.ToArray());
    }

    // Of an entity of the file, or of one in a model that stands in it.
    private static JsonObject ComponentsOf(Dictionary<string, JsonObject> entities, string id)
    {
        if (entities.TryGetValue(id, out var entity))
            return Child(entity, "components");
        for (var cut = id.LastIndexOf('/'); cut > 0; cut = id.LastIndexOf('/', cut - 1))
        {
            if (entities.TryGetValue(id[..cut], out var above))
                return Child(Child(above, "overrides"), id[(cut + 1)..]);
        }

        throw new InvalidOperationException($"The scene has no entity '{id}'.");

        static JsonObject Child(JsonObject of, string name)
        {
            if (of[name] is not JsonObject child)
                of[name] = child = [];
            return child;
        }
    }

    private JsonNode? ValueOf(Node node, GameExport export, GameValue value, Resources resources)
    {
        switch (export.Kind)
        {
            case GameExportKind.Value:
                return resources.Copy(value);
            case GameExportKind.Entity when value.Json.GetString() is { Length: > 0 } path:
                if (node.GetNodeOrNull(path) is { } target && _ids.TryGetValue(target, out var id))
                    return JsonValue.Create(id);
                Note($"{_ids[node]} ({node.GameType!.Name}): {export.Name} is the path '{path}', which is no entity of this scene; find it in a system");
                return null;
            case GameExportKind.Unsupported:
                Note($"{_ids[node]} ({node.GameType!.Name}): {export.Name} cannot be in a component; the scene had {resources.Copy(value)?.ToJsonString()}");
                return null;
            default:
                return null;
        }
    }

    /// <summary>The resources of the file, with those that the game's properties refer to.</summary>
    private sealed class Resources(JsonObject file)
    {
        private readonly Dictionary<(Dictionary<string, JsonElement> From, string Key), string> _copied = [];

        private JsonObject Table
        {
            get
            {
                if (file["resources"] is JsonObject table)
                    return table;
                table = [];
                file.Insert(file.IndexOf(file.First(static it => it.Key is "environment" or "entities").Key), "resources", table);
                return table;
            }
        }

        public JsonNode? Copy(GameValue value) => Copy(value.Json, value.Resources);

        public string Add(string type, JsonObject props)
        {
            var entry = new JsonObject { ["type"] = type };
            if (props.Count > 0)
                entry["props"] = props;
            foreach (var (known, other) in Table)
            {
                if (JsonNode.DeepEquals(other, entry))
                    return known;
            }

            var key = Free(type);
            Table[key] = entry;
            return key;
        }

        private string Free(string wanted)
        {
            var key = wanted;
            for (var i = 2; Table.ContainsKey(key); i++)
                key = $"{wanted}{i}";
            return key;
        }

        private JsonNode? Copy(JsonElement json, Dictionary<string, JsonElement> from)
        {
            switch (json.ValueKind)
            {
                case JsonValueKind.Array:
                    return new JsonArray([.. json.EnumerateArray().Select(it => Copy(it, from))]);
                case JsonValueKind.Object when json.TryGetProperty("res", out var res) && res.GetString() is { } key && from.TryGetValue(key, out var entry):
                    if (!_copied.TryGetValue((from, key), out var copy))
                    {
                        _copied[(from, key)] = copy = Free(key);
                        Table[copy] = null; // taken, also for one that refers to itself
                        Table[copy] = Copy(entry, from);
                    }

                    return new JsonObject { ["res"] = copy };
                case JsonValueKind.Object:
                    var result = new JsonObject();
                    foreach (var property in json.EnumerateObject())
                        result[property.Name] = Copy(property.Value, from);
                    return result;
                default:
                    return JsonNode.Parse(json.GetRawText());
            }
        }
    }
}
