using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.Serialization;

/// <summary>Builds the entities of a scene file in a world of their own, to capture as a prefab.</summary>
internal sealed class EntitySceneReader
{
    private readonly World _world;
    private readonly JsonElement _root;
    private readonly string _source;
    private readonly Dictionary<string, int> _versions = new(StringComparer.Ordinal);

    public EntitySceneReader(World world, JsonElement root, string source)
    {
        _world = world;
        _root = root;
        _source = source;
        Resources = new ResourceTable(SceneDocument.ParseResourceTable(root, source), source, keepKeys: true)
        {
            Entities = id => Ids.TryGetValue(id, out var entity) ? entity : throw new InvalidDataException($"there is no entity '{id}'"),
        };
    }

    public ResourceTable Resources { get; }

    public SceneEnvironment? Environment { get; private set; }

    public Dictionary<string, Entity> Ids { get; } = new(StringComparer.Ordinal);

    public List<(EntityScene Scene, string? Id, Entity[] Entities)> Instances { get; } = [];

    /// <summary>In the order of the file.</summary>
    public List<Entity> Entities { get; } = [];

    public void Read()
    {
        foreach (var property in _root.EnumerateObject())
        {
            if (property.Name is not ("format" or "uid" or "componentVersions" or "resources" or "environment" or "entities"))
                throw new InvalidDataException($"'{_source}' has an unknown \"{property.Name}\".");
        }

        if (_root.TryGetProperty("componentVersions", out var versions))
        {
            foreach (var version in versions.EnumerateObject())
                _versions[version.Name] = version.Value.GetInt32();
        }

        if (_root.TryGetProperty("environment", out var environment))
            Environment = Codecs.ResourceOf<SceneEnvironment>().Read(environment, Resources);

        // First all entities, so that components can refer to those further down.
        if (!_root.TryGetProperty("entities", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"'{_source}' has no \"entities\".");
        var entries = new List<(JsonElement Json, Entity Entity, string Where)>();
        foreach (var json in list.EnumerateArray())
        {
            var id = json.TryGetProperty("id", out var name) ? name.GetString() : null;
            var where = $"'{_source}', {(id is null ? $"entity {entries.Count + 1}" : $"\"{id}\"")}";
            foreach (var property in json.EnumerateObject())
            {
                if (property.Name is not ("id" or "parent" or "scene" or "components" or "overrides"))
                    throw new InvalidDataException($"{where} has an unknown \"{property.Name}\".");
            }

            var entity = json.TryGetProperty("scene", out var scene) ? SpawnScene(scene, id, where) : _world.Spawn();
            if (!json.TryGetProperty("scene", out _))
                Entities.Add(entity);
            if (id is not null && !Ids.TryAdd(id, entity))
                throw new InvalidDataException($"'{_source}' has two entities called \"{id}\".");
            entries.Add((json, entity, where));
        }

        foreach (var (json, entity, where) in entries)
        {
            if (json.TryGetProperty("parent", out var parent))
            {
                var above = Resources.FindEntity(parent.GetString()!);
                for (var at = above; !at.IsNull; at = _world.TryGet<Parent>(at, out var next) ? next.Value : default)
                {
                    if (at == entity)
                        throw new InvalidDataException($"{where} is attached to itself.");
                }

                _world.Add(entity, new Parent(above));
            }

            if (json.TryGetProperty("components", out var components))
                Apply(components, entity, where);
            if (json.TryGetProperty("overrides", out var overrides))
            {
                var id = json.TryGetProperty("id", out var name) ? name.GetString() : null;
                foreach (var part in overrides.EnumerateObject())
                {
                    if (id is null || !Ids.TryGetValue($"{id}/{part.Name}", out var target))
                        throw new InvalidDataException($"{where} overrides \"{part.Name}\", which its scene does not have.");
                    Apply(part.Value, target, $"{where}, \"{part.Name}\"");
                }
            }
        }

        // What is attached, and what it is attached to, has a global transform without the file saying so.
        foreach (var entity in Entities)
        {
            if (!_world.TryGet<Parent>(entity, out var parent))
                continue;
            AddGlobalTransform(_world, entity);
            AddGlobalTransform(_world, parent.Value);
        }
    }

    /// <summary>What an entity that is or has a parent needs to be placed.</summary>
    internal static void AddGlobalTransform(World world, Entity entity)
    {
        if (world.Has<LocalTransform>(entity) && !world.Has<GlobalTransform>(entity))
            world.Add<GlobalTransform>(entity);
        if (world.Has<LocalTransform2D>(entity) && !world.Has<GlobalTransform2D>(entity))
            world.Add<GlobalTransform2D>(entity);
    }

    private void Apply(JsonElement components, Entity entity, string where)
    {
        foreach (var component in components.EnumerateObject())
        {
            var schema = ComponentSchemas.Find(component.Name)
                ?? throw new InvalidDataException($"{where}: no component type is called '{component.Name}'. A struct needs [Component] to be in a scene file.");
            schema.Apply(_world, entity, component.Value, _versions.GetValueOrDefault(component.Name, 1), Resources, where);
        }
    }

    private Entity SpawnScene(JsonElement reference, string? id, string where)
    {
        if (Codecs.ResourceOf<EntityScene>().Read(reference, Resources) is not { } scene)
            throw new InvalidDataException($"{where} has no scene.");
        var spawned = new Entity[scene.Prefab.Count];
        _world.Spawn(scene.Prefab, spawned);
        Instances.Add((scene, id, spawned));
        foreach (var number in scene.Order)
            Entities.Add(spawned[number]);
        if (id is not null)
        {
            foreach (var (name, number) in scene.Ids)
                Ids.Add($"{id}/{name}", spawned[number]);
        }

        return scene.Prefab.HasRoot
            ? spawned[scene.Prefab.Root]
            : throw new InvalidDataException($"{where}: '{scene.ResourcePath}' has more than one entity without a parent, so it cannot be part of another scene.");
    }
}
