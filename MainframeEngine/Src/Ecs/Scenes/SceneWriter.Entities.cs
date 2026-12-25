using System.Buffers;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.Serialization;

/// <content>Scenes of entities (format 3).</content>
internal sealed partial class SceneWriter
{
    private readonly Dictionary<Entity, string> _ids = [];

    public override string? IdOf(Entity entity) => _ids.GetValueOrDefault(entity);

    /// <summary>
    /// Serializes a scene of entities. A scene or model within it is written as a reference and what was changed on its entities.
    /// </summary>
    public byte[] WriteEntities(EntityScene scene, string? uid)
    {
        using var world = new World();
        var spawned = new Entity[scene.Prefab.Count];
        world.Spawn(scene.Prefab, spawned);
        var entities = Array.ConvertAll(scene.Order, number => spawned[number]);
        foreach (var (id, number) in scene.Ids)
            _ids[spawned[number]] = id;

        // What each instance would be without changes, to compare with.
        var parts = new Dictionary<Entity, (int Instance, Entity Fresh)>();
        var meant = new Dictionary<Entity, Entity>();
        var roots = new Dictionary<Entity, SceneInstance>();
        var nameless = new HashSet<Entity>();
        for (var i = 0; i < scene.Instances.Count; i++)
            AddInstance(i, scene.Instances[i]);

        // Those that others refer to need a name too.
        var parents = new HashSet<Entity>();
        var schemas = new Dictionary<Entity, List<ComponentSchema>>();
        var next = 1;
        foreach (var root in roots.Keys)
            Name(root); // its entities are called after it
        foreach (var (entity, (_, fresh)) in parts)
        {
            if (roots.ContainsKey(entity) || _ids.ContainsKey(entity))
                continue;
            if (Changes(entity, fresh))
                throw new InvalidOperationException("An entity of a scene within the scene was changed and has no name to say so by. Give it an id in its own file.");
            nameless.Add(entity);
        }

        foreach (var entity in entities)
        {
            var archetype = world.Locate(entity, out _).Archetype;
            var list = schemas[entity] = [];
            var fresh = parts.TryGetValue(entity, out var part) ? part.Fresh : default;
            foreach (var component in archetype.Ids)
            {
                ref readonly var info = ref ComponentRegistry.Info(component);
                if (component == ComponentType<Parent>.Id)
                {
                    if (!fresh.IsNull && !roots.ContainsKey(entity))
                        continue; // as in its own file
                    parents.Add(world.Read<Parent>(entity).Value);
                    Name(world.Read<Parent>(entity).Value);
                    continue;
                }

                var schema = ComponentSchemas.Find(info.Type)
                    ?? throw new InvalidOperationException($"{info.Type.FullName} cannot be saved in a scene: it needs [Component].");
                if (!fresh.IsNull && HasComponent(world, fresh, component) && schema.Same(world, entity, fresh, meant))
                    continue;
                list.Add(schema);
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
            if (nameless.Contains(entity))
                throw new InvalidOperationException("The scene refers to an entity of a scene within it that has no name. Give it an id in its own file.");
            while (_ids.ContainsValue($"entity{next}"))
                next++;
            _ids[entity] = $"entity{next++}";
        }

        void AddInstance(int index, SceneInstance instance)
        {
            var fresh = new Entity[instance.Scene.Prefab.Count];
            world.Spawn(instance.Scene.Prefab, fresh);
            for (var i = 0; i < fresh.Length; i++)
            {
                parts[spawned[instance.Numbers[i]]] = (index, fresh[i]);
                meant[fresh[i]] = spawned[instance.Numbers[i]];
            }

            for (var i = 0; i < fresh.Length; i++)
            {
                var (entity, original) = (spawned[instance.Numbers[i]], fresh[i]);
                var isRoot = i == instance.Scene.Prefab.Root;
                if (isRoot)
                {
                    roots[entity] = instance;
                    if (instance.Id is { } id)
                        _ids[entity] = id; // it has the name from its own file too
                }

                var lost = false;
                foreach (var component in world.Locate(original, out _).Archetype.Ids)
                    lost |= !HasComponent(world, entity, component);
                if (!isRoot)
                    lost |= meant.GetValueOrDefault(ParentOf(original)) != ParentOf(entity);
                if (lost)
                    throw new InvalidOperationException($"'{instance.Scene.ResourcePath}' within the scene lost a component or was taken apart, which a scene file cannot say.");
            }
        }

        Entity ParentOf(Entity entity) => world.TryGet<Parent>(entity, out var parent) ? parent.Value : default;

        bool Changes(Entity entity, Entity fresh)
        {
            foreach (var component in world.Locate(entity, out _).Archetype.Ids)
            {
                if (component != ComponentType<Parent>.Id &&
                    (!HasComponent(world, fresh, component) || ComponentSchemas.Find(ComponentRegistry.Info(component).Type)?.Same(world, entity, fresh, meant) == false))
                    return true;
            }

            return false;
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
                var instance = roots.GetValueOrDefault(entity);
                if (instance is null && parts.ContainsKey(entity))
                    continue; // written with the root of its scene
                w.WriteStartObject();
                if (_ids.TryGetValue(entity, out var id))
                    w.WriteString("id", id);
                var attached = world.TryGet<Parent>(entity, out var parent) && !parent.Value.IsNull;
                if (attached)
                    w.WriteString("parent", _ids[parent.Value]);
                if (instance is not null)
                {
                    (_siteOwner, _siteMember) = (id ?? $"#{i}", "scene");
                    w.WritePropertyName("scene");
                    Codecs.ResourceOf<EntityScene>().Write(w, instance.Scene, this);
                }

                if (instance is null || schemas[entity].Exists(schema => !GoesWithoutSaying(schema, entity)))
                    WriteComponents(w, "components", entity, id ?? $"#{i}");
                if (instance is not null)
                    WriteOverrides(w, parts[entity].Instance, id!);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        void WriteOverrides(Utf8JsonWriter w, int instance, string id)
        {
            var any = false;
            foreach (var entity in entities)
            {
                if (roots.ContainsKey(entity) || !parts.TryGetValue(entity, out var part) || part.Instance != instance || !schemas[entity].Exists(schema => !GoesWithoutSaying(schema, entity)))
                    continue;
                if (!any)
                    w.WriteStartObject("overrides");
                any = true;
                WriteComponents(w, _ids[entity][(id.Length + 1)..], entity, _ids[entity]);
            }

            if (any)
                w.WriteEndObject();
        }

        bool GoesWithoutSaying(ComponentSchema schema, Entity entity) =>
            (schema.Type == typeof(GlobalTransform) || schema.Type == typeof(GlobalTransform2D)) && (!ParentOf(entity).IsNull || parents.Contains(entity));

        void WriteComponents(Utf8JsonWriter w, string property, Entity entity, string site)
        {
            w.WriteStartObject(property);
            foreach (var schema in schemas[entity])
            {
                if (GoesWithoutSaying(schema, entity))
                    continue;
                (_siteOwner, _siteMember) = (site, schema.Name);
                w.WritePropertyName(schema.Name);
                if (parts.TryGetValue(entity, out var part) && HasComponent(world, part.Fresh, schema.Component))
                    schema.WriteChanges(w, world, entity, part.Fresh, meant, this);
                else
                    schema.Write(w, world, entity, this);
            }

            w.WriteEndObject();
        }
    }

    private static bool HasComponent(World world, Entity entity, int component) => world.Locate(entity, out _).Archetype.ColumnOf(component) >= 0;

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
