using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>A change that a file has no way to say. It goes into the list for whoever changes the code.</summary>
[SuppressMessage("Design", "CA1064", Justification = "Only for within the assembly.")]
[SuppressMessage("Design", "CA1032", Justification = "It always has a reason.")]
internal sealed class CannotSayException(string reason) : Exception(reason);

/// <summary>
/// JSON that values are put into: it writes them as scene files have them, and collects the resources they refer to in the table of the file.
/// </summary>
internal abstract class EditedJson(JsonObject root) : SerializationContext, IDisposable
{
    private readonly World _scratch = new();
    private readonly Dictionary<Resource, string> _added = new(ReferenceEqualityComparer.Instance);

    // Where the value being written goes: the seed for the key of a new resource, as in SceneWriter.
    private string _site = "";

    public JsonObject Root { get; } = root;

    /// <summary>The key of a resource that the file has already.</summary>
    protected abstract string? KeyOf(Resource resource);

    /// <summary>The value of a field of a component.</summary>
    public JsonNode? Field(ComponentSchema schema, string field, object? value, string site)
    {
        var entity = _scratch.Spawn();
        schema.Unbox(_scratch, entity, null);
        var component = schema.Box(_scratch, entity);
        FieldSlot.FieldsOf(schema.Type).First(it => it.Name == field).SetValue(component, value);
        schema.Unbox(_scratch, entity, component);
        _site = $"{site}:{schema.Name}";
        return Written(writer => schema.WriteField(writer, _scratch, entity, field, this));
    }

    /// <summary>A component with the fields that are not those of a new one.</summary>
    public JsonNode Component(ComponentSchema schema, object value, string site)
    {
        var entity = _scratch.Spawn();
        schema.Unbox(_scratch, entity, value);
        _site = $"{site}:{schema.Name}";
        return Written(writer => schema.Write(writer, _scratch, entity, this))!;
    }

    /// <summary>The value of a property of a resource.</summary>
    public JsonNode? Property(PropertySlot slot, object? value, string site)
    {
        _site = $"{site}:{slot.Name}";
        var now = slot.Get();
        if (Equals(now, value))
            return Written(writer => slot.Property.Write(writer, slot.Resource, this));
        slot.Set(value); // it can only be written from the resource
        try
        {
            return Written(writer => slot.Property.Write(writer, slot.Resource, this));
        }
        finally
        {
            slot.Set(now);
        }
    }

    private static JsonNode? Written(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, SceneFormat.CompactWriteOptions))
            write(writer);
        return JsonNode.Parse(buffer.WrittenSpan);
    }

    public override string AddResource(Resource resource)
    {
        if (_added.TryGetValue(resource, out var key) || (key = KeyOf(resource)) is not null)
            return key;
        var info = TypeRegistry.Get(resource.GetType());
        if (resource is MissingResource || info is null)
            throw new CannotSayException($"a {resource.GetType().Name} cannot be written to a file");
        if (!resource.IsExternal && resource is ArrayMesh or Texture2D)
            throw new CannotSayException($"its {resource.GetType().Name} is part of a model or was made in code");

        var table = Table(Root, "resources");
        key = SceneWriter.KeyFor(info.Name, resource.Uid ?? resource.ResourcePath ?? _site, table.ContainsKey);
        _added[resource] = key; // before its own are written: they may refer to it
        var entry = new JsonObject();
        table[key] = entry;
        if (resource.IsExternal)
        {
            if (resource.Uid is not null)
                entry["ref"] = resource.Uid;
            entry["path"] = AssetDatabase.Current.ToProjectPath(resource.ResourcePath!);
            return key;
        }

        entry["type"] = info.Name;
        if (info.Version != 1)
            entry["v"] = info.Version;
        var props = new JsonObject();
        foreach (var property in info.Properties)
        {
            if (info.DefaultInstance is { } fresh && property.ValueEquals(resource, fresh))
                continue;
            _site = $"{key}:{property.Name}";
            props[property.Name] = Written(writer => property.Write(writer, resource, this));
        }

        if (props.Count > 0)
            entry["props"] = props;
        return key;
    }

    /// <summary>The object of this name in another; an empty one is put there when there is none.</summary>
    protected static JsonObject Table(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject table)
            return table;
        table = [];
        parent[name] = table;
        return table;
    }

    /// <summary>The keys of the table that something refers to, also through others in it.</summary>
    protected HashSet<string> UsedResources()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, node) in Root)
        {
            if (name != "resources")
                Visit(node);
        }

        return used;

        void Visit(JsonNode? node)
        {
            if (node is JsonArray list)
            {
                foreach (var each in list)
                    Visit(each);
            }
            else if (node is JsonObject it)
            {
                if (it.Count == 1 && it["res"] is JsonValue reference && reference.TryGetValue<string>(out var key))
                {
                    if (used.Add(key))
                        Visit(Root["resources"]?[key]);
                    return;
                }

                foreach (var (_, each) in it)
                    Visit(each);
            }
        }
    }

    /// <summary>As text, laid out like all files of the engine. Resources that only something from before referred to are taken out.</summary>
    public byte[] ToBytes(IReadOnlySet<string>? usedBefore = null)
    {
        if (Root["resources"] is JsonObject table)
        {
            var used = UsedResources();
            foreach (var key in table.Select(static pair => pair.Key).ToArray())
            {
                if (!used.Contains(key) && (_added.ContainsValue(key) || usedBefore?.Contains(key) == true))
                    table.Remove(key);
            }

            if (table.Count == 0)
                Root.Remove("resources");
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, SceneFormat.CompactWriteOptions))
            Root.WriteTo(writer);
        return SceneJsonLayout.Format(buffer.WrittenSpan);
    }

    public void Dispose() => _scratch.Dispose();
}

/// <summary>
/// A scene or resource file of the project, with some of the changes in it. Only what was changed is different from the file on the disk; whatever else the game
/// did is not in it.
/// </summary>
internal sealed class EditedFile : EditedJson
{
    private readonly string _path;
    private readonly SceneEntities? _level; // when the file is that of the current scene
    private readonly JsonObject[] _entries;
    private readonly HashSet<string> _usedBefore;
    private readonly Dictionary<Entity, string> _pasted = [];

    private EditedFile(string path, JsonObject root, World? world)
        : base(root)
    {
        _path = path;
        _level = world?.HasResource<SceneEntities>() == true && world.Resource<SceneEntities>() is { } level && level.Path == path ? level : null;
        _entries = root["entities"] is JsonArray list ? [.. list.OfType<JsonObject>()] : [];
        _usedBefore = UsedResources();
    }

    /// <param name="path">Its path in the project.</param>
    /// <param name="source">Where it is on the disk.</param>
    /// <param name="world">The world, for the names of entities that components refer to.</param>
    public static EditedFile Read(string path, string source, World? world) =>
        JsonNode.Parse(File.ReadAllBytes(source), documentOptions: SceneFormat.ReadOptions) is JsonObject root // disk-io: the source of a file of the game, about to be changed
            ? new EditedFile(path, root, world)
            : throw new InvalidDataException($"'{path}' is not an object.");

    public byte[] ToBytes() => ToBytes(_usedBefore);

    /// <summary>The names that pasted entities have in the file.</summary>
    public IReadOnlyDictionary<Entity, string> Pasted => _pasted;

    protected override string? KeyOf(Resource resource)
    {
        if (!resource.IsExternal)
            return ResourceFiles.Find(resource) is { } home && home.File == _path && home.Key.Length > 0 && Root["resources"]?[home.Key] is not null ? home.Key : null;
        foreach (var (key, entry) in Root["resources"] as JsonObject ?? [])
        {
            if (entry is JsonObject it && !it.ContainsKey("type") && ((resource.Uid is { } uid && Text(it, "ref") == uid) || Text(it, "path") == resource.ResourcePath))
                return key;
        }

        return null;
    }

    public override string? IdOf(Entity entity)
    {
        if (entity.IsNull)
            return null;
        if (_pasted.TryGetValue(entity, out var id) || _level?.NameOf(entity) is { Length: > 0 } && (id = _level.NameOf(entity)) is not null)
            return id;
        throw new CannotSayException("it refers to an entity that has no id in the file");
    }

    private static string? Text(JsonObject json, string name) => json[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // ── Changes ────────────────────────────────────────────────────────────────

    public void Apply(PendingChange change)
    {
        switch (change)
        {
            case PendingValue it:
                Apply(it);
                break;
            case PendingComponent it:
                Apply(it);
                break;
            case PendingProperty it:
                Apply(it);
                break;
            case PendingPaste it:
                Apply(it);
                break;
            case PendingDeletion it:
                Apply(it);
                break;
        }
    }

    private void Apply(PendingValue change)
    {
        var (place, schema) = (change.Place, change.Field.Schema);
        var value = Field(schema, change.Field.Info.Name, change.Field.InFile(change.After), Site(place));
        CheckVersion(schema);
        Table(ComponentsOf(place), schema.Name)[change.Field.Info.Name] = value;
    }

    private void Apply(PendingComponent change)
    {
        var place = change.Place;
        var value = change.After is { } after ? Component(change.Schema, after, Site(place)) : null;
        CheckVersion(change.Schema);
        if (value is null && (place.IsWithin || Find(place).ContainsKey("scene")))
            throw new CannotSayException("a component cannot be taken from a part of another scene or a model");
        var components = ComponentsOf(place);
        components.Remove(change.Schema.Name);
        if (value is not null)
            components[change.Schema.Name] = value;
    }

    private void Apply(PendingProperty change)
    {
        var key = ResourceFiles.Find(change.Slot.Resource)?.Key;
        var entry = key is null ? null : key.Length == 0 ? Root : Root["resources"]?[key] as JsonObject;
        var info = TypeRegistry.Get(change.Slot.Resource.GetType())!;
        if (entry is null || Text(entry, "type") != info.Name)
            throw new CannotSayException("the file does not have the resource any more");
        if ((entry["v"]?.GetValue<int>() ?? 1) != info.Version)
            throw new CannotSayException($"the file has an older {info.Name}: save it with this version first");
        Table(entry, "props")[change.Slot.Name] = Property(change.Slot, change.After, key!);
    }

    /// <summary>Takes the entity from the file, with everything that the file attaches to it.</summary>
    private void Apply(PendingDeletion change)
    {
        var gone = new List<JsonObject>();
        foreach (var place in change.Taken.Places.Values)
        {
            if (place.Scene != _path)
                continue; // the game had attached it
            if (!place.IsWithin)
                gone.Add(Find(place));
            else if (place == change.Place)
                throw new CannotSayException("a part of another scene or a model cannot be left out");
        }

        for (var i = 0; i < gone.Count; i++)
        {
            if (Text(gone[i], "id") is { } id)
                gone.AddRange(_entries.Where(entry => !gone.Contains(entry) && Text(entry, "parent") is { } parent && (parent == id || parent.StartsWith(id + "/", StringComparison.Ordinal))));
        }

        foreach (var entry in gone)
            (entry.Parent as JsonArray)?.Remove(entry);
    }

    private void Apply(PendingPaste change)
    {
        var copy = change.Copy;
        var parent = copy.Parent.IsNull ? null : IdOf(copy.Parent);
        var entities = new List<EntityCopy.Entry>();
        foreach (var it in copy.Entries)
        {
            // What is in a scene or model comes with it.
            if (change.Origins.GetValueOrDefault(it.Entity) is { IsWithin: true } && copy.Entries.Any(root => change.Origins.GetValueOrDefault(root.Entity) is { } origin && IsInstance(origin) && copy.IsUnder(it.Entity, root.Entity)))
                continue;
            entities.Add(it);
            _pasted[it.Entity] = FreeId(copy.Places[it.Entity].Name);
        }

        var made = new List<JsonObject>();
        foreach (var it in entities)
        {
            var id = _pasted[it.Entity];
            var origin = change.Origins.GetValueOrDefault(it.Entity);
            var entry = origin is not null && IsInstance(origin) ? (JsonObject)Find(origin).DeepClone() : new JsonObject();
            var above = it.Entity == copy.Root ? parent : IdOf(it.Parent);
            entry.Remove("id");
            entry.Remove("parent");
            if (above is not null)
                entry.Insert(0, "parent", above);
            entry.Insert(0, "id", id);
            var components = Table(entry, "components");
            foreach (var (schema, value) in it.Components)
            {
                if (entry.ContainsKey("scene"))
                {
                    if (schema.Type == typeof(LocalTransform) || schema.Type == typeof(LocalTransform2D)) // the rest is as in the scene, whatever the game did to it since
                        components[schema.Name] = Component(schema, value, id);
                    continue;
                }

                if (schema.Type == typeof(GlobalTransform) || schema.Type == typeof(GlobalTransform2D))
                {
                    if (above is not null || entities.Exists(other => other.Parent == it.Entity) || (origin?.Scene == _path && Find(origin)["components"]?[schema.Name] is null))
                        continue; // goes without saying, or the engine gave it one
                }

                CheckVersion(schema);
                components[schema.Name] = Component(schema, value, id);
            }

            made.Add(entry);
        }

        foreach (var (entity, schema, field, value) in change.Edited)
        {
            var origin = change.Origins.GetValueOrDefault(entity);
            var at = entities.FindIndex(it => it.Entity == entity);
            if (at >= 0 && !IsInstance(origin))
                continue; // it was written with the rest
            if (field is null)
                throw new CannotSayException($"{schema.Name} was added to or removed from a pasted scene or model: keep the paste first");
            CheckVersion(schema);
            JsonObject components;
            if (at >= 0)
            {
                components = Table(made[at], "components");
            }
            else
            {
                at = entities.FindIndex(it => IsInstance(change.Origins.GetValueOrDefault(it.Entity)) && copy.IsUnder(entity, it.Entity));
                var root = at < 0 ? null : change.Origins[entities[at].Entity].Id;
                if (root is null || origin?.Id?.StartsWith(root + "/", StringComparison.Ordinal) != true)
                    throw new CannotSayException("a part of a pasted scene or model was changed that has no id to say so by");
                components = Table(Table(made[at], "overrides"), origin.Id[(root.Length + 1)..]);
            }

            Table(components, schema.Name)[field] = Field(schema, field, value, _pasted[entities[at].Entity]);
        }

        foreach (var entry in made)
            (Root["entities"] as JsonArray)!.Add(entry);
    }

    private bool IsInstance([NotNullWhen(true)] FilePlace? origin) => origin is { IsWithin: false } && origin.Scene == _path && Find(origin).ContainsKey("scene");

    private string FreeId(string name)
    {
        var stem = name.Replace('/', ' ');
        for (var i = 1; ; i++)
        {
            var id = i == 1 ? stem : $"{stem} {i}";
            if (!_pasted.ContainsValue(id) && !Array.Exists(_entries, entry => Text(entry, "id") == id))
                return id;
        }
    }

    // ── Finding things in it ───────────────────────────────────────────────────

    private static string Site(FilePlace place) => place.Id ?? $"#{place.Entry}";

    private JsonObject Find(FilePlace place)
    {
        var found = place.Id is { } id
            ? Array.Find(_entries, entry => Text(entry, "id") == id)
            : place.Entry >= 0 && place.Entries == _entries.Length && !_entries[place.Entry].ContainsKey("id") ? _entries[place.Entry] : null;
        return found ?? throw new CannotSayException("the file does not have the entity any more");
    }

    private JsonObject ComponentsOf(FilePlace place)
    {
        if (!place.IsWithin)
            return Table(Find(place), "components");
        if (place.Id is not { } id)
            throw new CannotSayException("it is part of another scene or a model, and has no id to say so by");
        for (var at = id.LastIndexOf('/'); at > 0; at = id.LastIndexOf('/', at - 1))
        {
            if (Array.Find(_entries, entry => Text(entry, "id") == id[..at]) is { } root && root.ContainsKey("scene"))
                return Table(Table(root, "overrides"), id[(at + 1)..]);
        }

        throw new CannotSayException("the file does not have the entity any more");
    }

    // The fields of a component are written as they are now, so the file must have the same version of it.
    private void CheckVersion(ComponentSchema schema)
    {
        var version = Root["componentVersions"]?[schema.Name]?.GetValue<int>() ?? 1;
        if (version == schema.Version)
            return;
        if (Has(Root["entities"]))
            throw new CannotSayException($"the file has an older {schema.Name}: save it with this version first");
        Table(Root, "componentVersions")[schema.Name] = schema.Version;

        bool Has(JsonNode? node) => node switch
        {
            JsonArray list => list.Any(Has),
            JsonObject it => it.ContainsKey(schema.Name) || it.Any(pair => Has(pair.Value)),
            _ => false,
        };
    }
}
