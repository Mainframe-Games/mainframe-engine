using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// What <c>--watch-out</c> writes of a scene of entities (docs/upgrade/2.0/sameness.md#watching-entities): places and component fields, under the names that the watch
/// list gives them, so that a run compares with one of the same game on the nodes of 1.x.
/// </summary>
internal sealed class WatchedEntities(World world, SceneEntities scene) : SerializationContext
{
    internal const string PositionName = "position", RotationName = "rotation";

    public SceneEntities Scene => scene;

    /// <summary>The place of every body in the scene that can move, by its id.</summary>
    public void WriteBodies(Utf8JsonWriter json)
    {
        foreach (var entity in scene.All)
        {
            var moves = world.IsAlive(entity)
                && (world.TryGet<Body2D>(entity, out var flat) && flat.Mode != BodyMode.Static || world.TryGet<Body3D>(entity, out var body) && body.Mode != BodyMode.Static);
            if (!moves)
                continue;
            json.WriteStartObject(scene.NameOf(entity));
            WriteValue(json, entity, PositionName);
            WriteValue(json, entity, RotationName);
            json.WriteEndObject();
        }
    }

    /// <summary>One entry of the watch list; null while there is no such entity.</summary>
    /// <param name="json">Where to.</param>
    /// <param name="name">What the file calls it: the path of the node it was in 1.x.</param>
    /// <param name="target">The id of the entity, or <c>Component.Field=value</c>. Null looks for the id <paramref name="name"/>, then for the last part of it.</param>
    /// <param name="values">What to write of it.</param>
    public void Write(Utf8JsonWriter json, string name, string? target, string[] values)
    {
        var entity = Find(name, target);
        if (!world.IsAlive(entity))
        {
            json.WriteNull(name);
            return;
        }

        json.WriteStartObject(name);
        foreach (var value in values)
            WriteValue(json, entity, value);
        json.WriteEndObject();
    }

    /// <summary>Resources are written as their file, or as their type for one that has none.</summary>
    public override string AddResource(Resource resource) => resource.ResourcePath ?? resource.GetType().Name;

    /// <inheritdoc/>
    public override string? IdOf(Entity entity) => scene.NameOf(entity) is { Length: > 0 } id ? id : null;

    private Entity Find(string name, string? target)
    {
        if (target is null)
            return scene.Find(name) is { IsNull: false } found ? found : scene.Find(name[(name.LastIndexOf('/') + 1)..]);
        if (target.Split('=', 2) is not [var field, var wanted])
            return scene.Find(target);

        var (schema, member) = Field(field);
        foreach (var chunk in world.GetQuery([schema.Component], []))
        {
            foreach (var entity in chunk.Entities)
            {
                if (Text(schema, entity, member) == wanted)
                    return entity;
            }
        }

        return Entity.Null;
    }

    private string Text(ComponentSchema schema, Entity entity, string field)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
            schema.WriteField(json, world, entity, field, this);
        return Encoding.UTF8.GetString(buffer.ToArray()).Trim('"');
    }

    // "Health" is that field of whichever component has it; "Health=Vitals.Left" says which, and what the file calls it.
    private void WriteValue(Utf8JsonWriter json, Entity entity, string value)
    {
        var (name, source) = value.Split('=', 2) is [var given, var from] ? (given, from) : (value, value);
        json.WritePropertyName(name);
        if (source is PositionName or RotationName && WritePlace(json, world, entity, source))
            return;

        if (source.Contains('.', StringComparison.Ordinal))
        {
            var (schema, field) = Field(source);
            if (Has(schema, entity))
                schema.WriteField(json, world, entity, field, this);
            else
                json.WriteNullValue();
            return;
        }

        var having = ComponentSchemas.All.Where(schema => schema.HasField(source) && Has(schema, entity)).ToArray();
        if (having.Length > 1)
            throw new InvalidDataException($"--watch: {string.Join(" and ", having.Select(static schema => schema.Name))} have a field '{source}'; write \"{name}={having[0].Name}.{source}\".");
        if (having.Length == 0)
            json.WriteNullValue();
        else
            having[0].WriteField(json, world, entity, source, this);
    }

    private bool Has(ComponentSchema schema, Entity entity) => world.Has(entity, schema.Component);

    /// <summary>Where an entity is drawn, in the world: a body is between its last two steps. False, and nothing written, for one without a place.</summary>
    internal static bool WritePlace(Utf8JsonWriter json, World world, Entity entity, string what)
    {
        if (world.Has<LocalTransform2D>(entity))
        {
            var place = EntityPlace.Next2D(world, entity);
            if (what == PositionName)
                Write(json, place.Origin.X, place.Origin.Y);
            else
                json.WriteNumberValue(place.Rotation);
            return true;
        }

        if (!EntityPlace.TryNext(world, entity, out var found, out var cell))
            return false;
        if (what == PositionName)
        {
            var at = found.Translation + cell.RelativeTo(default);
            Write(json, at.X, at.Y, at.Z);
            return true;
        }

        var turn = found.ToTransform3D().Basis.GetRotation();
        Write(json, turn.X, turn.Y, turn.Z, turn.W);
        return true;
    }

    private static (ComponentSchema Schema, string Field) Field(string source)
    {
        var dot = source.LastIndexOf('.');
        return dot > 0 && ComponentSchemas.Find(source[..dot]) is { } schema && schema.HasField(source[(dot + 1)..])
            ? (schema, source[(dot + 1)..])
            : throw new InvalidDataException($"--watch: '{source}' is no saved field of a component (Component.Field).");
    }

    /// <summary>An array of numbers.</summary>
    internal static void Write(Utf8JsonWriter json, params ReadOnlySpan<float> numbers)
    {
        json.WriteStartArray();
        foreach (var number in numbers)
            json.WriteNumberValue(float.IsFinite(number) ? number : 0f); // JSON has no NaN; a NaN pose is a bug elsewhere
        json.WriteEndArray();
    }
}
