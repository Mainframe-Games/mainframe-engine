using System.Globalization;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>Entities as the debug link shows them: saved fields as scene files have them, those of other components as text.</summary>
internal static class EntityJson
{
    /// <summary>An entity from its id in the scene, or from what <see cref="Entity.ToString"/> gives (<c>12v1</c>).</summary>
    public static Entity Resolve(World world, string target)
    {
        if (world.HasResource<SceneEntities>() && world.Resource<SceneEntities>().Find(target) is { IsNull: false } named)
            return world.IsAlive(named) ? named : throw new DebugException(DebugException.Failed, $"The entity '{target}' is gone.");
        if (target.Split('v') is [var index, var generation]
            && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var i)
            && uint.TryParse(generation, NumberStyles.None, CultureInfo.InvariantCulture, out var g))
        {
            var entity = Entity.FromBits(((ulong)g << 32) | (uint)i);
            return world.IsAlive(entity) ? entity : throw new DebugException(DebugException.Failed, $"There is no entity {target} (any more).");
        }

        throw new DebugException(DebugException.Failed, $"The scene has no entity '{target}'; inspect.find looks for a part of a name.");
    }

    /// <summary>What <c>Component.Field</c> names on an entity.</summary>
    public static (ComponentSchema Schema, string Field) Field(World world, Entity entity, string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0)
            throw DebugException.Params($"'{name}' is not Component.Field, as LocalTransform.Position.");
        var schema = ComponentSchemas.Find(name[..dot]) ?? throw DebugException.Params($"No component with saved fields is called '{name[..dot]}'.");
        if (!world.Has(entity, schema.Component))
            throw new DebugException(DebugException.Failed, $"The entity has no {schema.Name}. It has: {string.Join(", ", ComponentsOf(world, entity))}.");
        return schema.HasField(name[(dot + 1)..])
            ? (schema, name[(dot + 1)..])
            : throw DebugException.Params($"{schema.Name} has no saved field '{name[(dot + 1)..]}'. It has: {string.Join(", ", schema.FieldNames)}.");
    }

    /// <summary>Finding none of a component is an answer; one that does not exist is a mistake.</summary>
    public static void EnsureComponent(World world, string name)
    {
        if (ComponentSchemas.Find(name) is not null)
            return;
        for (var id = 0; id < ComponentRegistry.Count; id++)
        {
            if (ComponentRegistry.Info(id).Type.Name == name)
                return;
        }

        var buffer = new Entity[1];
        var used = WorldInspector.Archetypes(world)
            .Where(archetype => WorldInspector.Entities(world, archetype.Id, 0, buffer) > 0)
            .SelectMany(_ => ComponentsOf(world, buffer[0]))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        throw DebugException.Params($"No component '{name}' was used so far. Entities have: {string.Join(", ", used)}.");
    }

    public static void Set(World world, Entity entity, ComponentSchema schema, string field, JsonElement value)
    {
        var fields = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [field] = value });
        schema.Apply(world, entity, fields, schema.Version, new Reader(world), NameOf(world, entity));
    }

    /// <summary>An entity with <paramref name="only"/> these components, or with its place and all of them.</summary>
    public static void Write(Utf8JsonWriter json, World world, Entity entity, string[]? only)
    {
        var described = WorldInspector.Describe(world, entity);
        if (only is not null)
        {
            if (Array.Find(only, name => !Array.Exists(described, c => c.Name == name)) is { } missing)
                throw new DebugException(DebugException.Failed, $"The entity has no {missing}. It has: {string.Join(", ", described.Select(static c => c.Name))}.");
            described = Array.FindAll(described, c => only.Contains(c.Name));
        }

        json.WriteStartObject();
        WriteHead(json, world, entity);
        if (only is null)
            WritePlace(json, world, entity);
        json.WriteStartObject("components");
        foreach (var each in described)
        {
            json.WriteStartObject(each.Name);
            if (ComponentSchemas.Find(each.Name) is { } schema && world.Has(entity, schema.Component))
            {
                foreach (var field in schema.FieldNames)
                {
                    json.WritePropertyName(field);
                    schema.WriteField(json, world, entity, field, new Names(world));
                }
            }
            else
            {
                foreach (var field in each.Fields)
                    json.WriteString(field.Name, field.Value);
            }

            json.WriteEndObject();
        }

        json.WriteEndObject();
        json.WriteEndObject();
    }

    /// <summary>Entities by a part of their name (only those of the scene have one), by a component, or by both.</summary>
    public static void WriteFound(Utf8JsonWriter json, World world, string? name, string? component, int limit)
    {
        var found = 0;
        json.WriteStartObject();
        json.WriteStartArray("entities");
        if (name is not null)
        {
            var scene = world.HasResource<SceneEntities>() ? world.Resource<SceneEntities>() : SceneEntities.None;
            foreach (var entity in scene.All)
            {
                if (!world.IsAlive(entity) || !scene.NameOf(entity).Contains(name, StringComparison.OrdinalIgnoreCase))
                    continue;
                var components = ComponentsOf(world, entity);
                if ((component is null || components.Contains(component)) && found++ < limit)
                    WriteShort(json, world, entity, components);
            }
        }
        else
        {
            var buffer = new Entity[limit];
            foreach (var archetype in WorldInspector.Archetypes(world))
            {
                var read = WorldInspector.Entities(world, archetype.Id, 0, buffer.AsSpan(0, Math.Max(1, limit - found)));
                var components = ComponentsOf(world, buffer[0]);
                if (component is not null && !components.Contains(component))
                    continue;
                foreach (var entity in buffer.AsSpan(0, Math.Clamp(limit - found, 0, read)))
                    WriteShort(json, world, entity, components);
                found += archetype.Entities;
            }
        }

        json.WriteEndArray();
        json.WriteNumber("found", found); // also those beyond the limit
        json.WriteEndObject();
    }

    private static void WriteShort(Utf8JsonWriter json, World world, Entity entity, string[] components)
    {
        json.WriteStartObject();
        WriteHead(json, world, entity);
        json.WriteStartArray("components");
        foreach (var component in components)
            json.WriteStringValue(component);
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteHead(Utf8JsonWriter json, World world, Entity entity)
    {
        json.WriteString("entity", entity.ToString());
        if (WorldInspector.NameOf(world, entity) is { Length: > 0 } name)
            json.WriteString("name", name);
        if (world.TryGet<Parent>(entity, out var parent) && !parent.Value.IsNull)
            json.WriteString("parent", NameOf(world, parent.Value));
    }

    private static void WritePlace(Utf8JsonWriter json, World world, Entity entity)
    {
        if (!world.Has<LocalTransform>(entity) && !world.Has<LocalTransform2D>(entity))
            return;
        json.WritePropertyName(WatchedEntities.PositionName);
        if (!WatchedEntities.WritePlace(json, world, entity, WatchedEntities.PositionName))
            json.WriteNullValue();
        json.WritePropertyName(WatchedEntities.RotationName);
        if (!WatchedEntities.WritePlace(json, world, entity, WatchedEntities.RotationName))
            json.WriteNullValue();
    }

    public static string[] ComponentsOf(World world, Entity entity) => Array.ConvertAll(WorldInspector.Describe(world, entity), static c => c.Name);

    private static string NameOf(World world, Entity entity) =>
        WorldInspector.NameOf(world, entity) is { Length: > 0 } name ? name : entity.ToString();

    /// <summary>Writes references by name, and resources by their file.</summary>
    internal sealed class Names(World world) : SerializationContext
    {
        public override string AddResource(Resource resource) => resource.ResourcePath ?? resource.GetType().Name;

        public override string? IdOf(Entity entity) => NameOf(world, entity);
    }

    private sealed class Reader(World world) : DeserializationContext
    {
        public override Resource GetResource(string key) => ResourceLoader.Load<Resource>(key);

        public override Entity FindEntity(string id) => Resolve(world, id);
    }
}

/// <summary>A value of an entity that is written again and again: <c>position</c>, <c>rotation</c>, or a saved field.</summary>
internal sealed class EntityField
{
    private readonly JsonEncodedText _name;
    private readonly string _field;
    private readonly ComponentSchema? _schema;
    private readonly EntityJson.Names _names;

    private EntityField(World world, string name, ComponentSchema? schema, string field) =>
        (_name, _schema, _field, _names) = (JsonEncodedText.Encode(name), schema, field, new EntityJson.Names(world));

    public static EntityField Of(World world, Entity entity, string name)
    {
        if (name is WatchedEntities.PositionName or WatchedEntities.RotationName)
            return new EntityField(world, name, null, name);
        var (schema, field) = EntityJson.Field(world, entity, name);
        return new EntityField(world, name, schema, field);
    }

    public void Write(Utf8JsonWriter json, World world, Entity entity)
    {
        json.WritePropertyName(_name);
        if (_schema is null ? !WatchedEntities.WritePlace(json, world, entity, _field) : !world.Has(entity, _schema.Component))
            json.WriteNullValue();
        else
            _schema?.WriteField(json, world, entity, _field, _names);
    }
}
