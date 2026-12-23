using System.Buffers;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.Serialization;

/// <content>Scenes of entities (format 3).</content>
internal sealed partial class SceneWriter
{
    private readonly Dictionary<Entity, string> _ids = [];

    public override string? IdOf(Entity entity) => _ids.GetValueOrDefault(entity);

    /// <summary>Serializes a scene of entities. Scenes in it are written out as the entities they made.</summary>
    public byte[] WriteEntities(EntityScene scene, string? uid)
    {
        using var world = new World();
        var spawned = new Entity[scene.Prefab.Count];
        world.Spawn(scene.Prefab, spawned);
        var entities = Array.ConvertAll(scene.Order, number => spawned[number]);
        foreach (var (id, number) in scene.Ids)
            _ids[spawned[number]] = id;

        // Those that others refer to need a name too.
        var parents = new HashSet<Entity>();
        var schemas = new Dictionary<Entity, List<ComponentSchema>>();
        var next = 1;
        foreach (var entity in entities)
        {
            var archetype = world.Locate(entity, out _).Archetype;
            var list = schemas[entity] = [];
            foreach (var component in archetype.Ids)
            {
                ref readonly var info = ref ComponentRegistry.Info(component);
                if (component == ComponentType<Parent>.Id)
                {
                    parents.Add(world.Read<Parent>(entity).Value);
                    Name(world.Read<Parent>(entity).Value);
                    continue;
                }

                list.Add(ComponentSchemas.Find(info.Type)
                    ?? throw new InvalidOperationException($"{info.Type.FullName} cannot be saved in a scene: it needs [Component]."));
                foreach (var target in EntitiesIn(world, entity, component))
                    Name(target);
            }

            list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        }

        var versions = schemas.Values.SelectMany(static list => list).Where(static schema => schema.Version != 1).Distinct().OrderBy(static schema => schema.Name, StringComparer.Ordinal).ToArray();
        using (var sink = new Utf8JsonWriter(Stream.Null, DiscoveryOptions))
        {
            WriteBody(sink);
            for (var i = 0; i < _resources.Count; i++)
                WriteResourceEntry(sink, _resources[i]);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, SceneFormat.CompactWriteOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("format", EntityScene.Format);
            if (uid is not null)
                w.WriteString("uid", uid);
            if (versions.Length > 0)
            {
                w.WriteStartObject("componentVersions");
                foreach (var schema in versions)
                    w.WriteNumber(schema.Name, schema.Version);
                w.WriteEndObject();
            }

            WriteResourceTable(w);
            WriteBody(w);
            w.WriteEndObject();
        }

        return SceneJsonLayout.Format(buffer.WrittenSpan);

        void Name(Entity entity)
        {
            if (entity.IsNull || _ids.ContainsKey(entity))
                return;
            while (_ids.ContainsValue($"entity{next}"))
                next++;
            _ids[entity] = $"entity{next++}";
        }

        void WriteBody(Utf8JsonWriter w)
        {
            if (scene.Environment is { } environment)
            {
                (_siteOwner, _siteMember) = ("", "environment");
                w.WritePropertyName("environment");
                Codecs.ResourceOf<SceneEnvironment>().Write(w, environment, this);
            }

            w.WriteStartArray("entities");
            for (var i = 0; i < entities.Length; i++)
            {
                var entity = entities[i];
                w.WriteStartObject();
                if (_ids.TryGetValue(entity, out var id))
                    w.WriteString("id", id);
                var attached = world.TryGet<Parent>(entity, out var parent) && !parent.Value.IsNull;
                if (attached)
                    w.WriteString("parent", _ids[parent.Value]);
                w.WriteStartObject("components");
                foreach (var schema in schemas[entity])
                {
                    if ((schema.Type == typeof(GlobalTransform) || schema.Type == typeof(GlobalTransform2D)) && (attached || parents.Contains(entity)))
                        continue; // goes without saying
                    (_siteOwner, _siteMember) = (id ?? $"#{i}", schema.Name);
                    w.WritePropertyName(schema.Name);
                    schema.Write(w, world, entity, this);
                }

                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }
    }

    private static unsafe List<Entity> EntitiesIn(World world, Entity entity, int component)
    {
        var found = new List<Entity>();
        ref readonly var info = ref ComponentRegistry.Info(component);
        if (info.EntityOffsets.Length == 0)
            return found;
        var chunk = world.Locate(entity, out var row);
        var at = chunk.Data + chunk.Offsets[chunk.Archetype.ColumnOf(component)] + (row * info.Size);
        foreach (var offset in info.EntityOffsets)
            found.Add(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<Entity>(at + offset));
        return found;
    }
}
