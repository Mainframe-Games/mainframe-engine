using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>An entity and what is attached to it, as values: to paste, or to bring back.</summary>
internal sealed class EntityCopy
{
    private readonly World _world;
    private readonly List<(Entity From, List<Part> Parts)> _entities = [];
    private readonly Dictionary<Entity, Entity> _parents = [];

    // Either a component that files hold, or the bytes of one that only the game knows.
    private readonly record struct Part(int Id, ComponentSchema? Schema, object? Value, byte[] Bytes);

    /// <summary>The entities it was made from; the first is what the others are attached to.</summary>
    public IEnumerable<Entity> Sources => _entities.Select(static it => it.From);

    /// <summary>The first of them.</summary>
    public Entity Root => _entities[0].From;

    /// <summary>What the first was attached to.</summary>
    public Entity Parent { get; }

    /// <summary>Where files have them.</summary>
    public Dictionary<Entity, FilePlace> Places { get; } = [];

    /// <param name="world">The world.</param>
    /// <param name="root">The entity.</param>
    /// <param name="exact">
    /// To bring back the same entities: with all that the game keeps in its own components. Otherwise like new ones, with the fields that a file holds. What the engine keeps
    /// for itself (which light in the renderer, which body in the physics) is left out either way, and made again.
    /// </param>
    public EntityCopy(World world, Entity root, bool exact)
    {
        _world = world;
        world.Hierarchy.Update(); // something may just have been pasted or attached
        Parent = EntityList.ParentOf(world, root);
        var open = new Queue<Entity>([root]);
        while (open.TryDequeue(out var entity))
        {
            var parts = new List<Part>();
            foreach (var id in world.Locate(entity, out _).Archetype.Ids)
            {
                var type = ComponentRegistry.Info(id).Type;
                var schema = ComponentSchemas.Find(type);
                var isGames = type.Assembly != typeof(World).Assembly;
                if (schema is not null && !(exact && isGames))
                    parts.Add(new Part(id, schema, schema.Box(world, entity), []));
                else if (isGames || id == ComponentType<Parent>.Id)
                    parts.Add(new Part(id, null, null, world.Bytes(entity, id).ToArray()));
            }

            _entities.Add((entity, parts));
            _parents[entity] = EntityList.ParentOf(world, entity);
            Places[entity] = FilePlace.Of(world, entity);
            foreach (var child in world.Hierarchy.ChildrenOf(entity))
            {
                if (world.IsAlive(child))
                    open.Enqueue(child);
            }
        }
    }

    // ── As values, for the list of changes ─────────────────────────────────────

    /// <summary>One of them, with what files can hold of it.</summary>
    public readonly record struct Entry(Entity Entity, Entity Parent, IEnumerable<(ComponentSchema Schema, object Value)> Components);

    /// <summary>What it is attached to comes before an entity.</summary>
    public IEnumerable<Entry> Entries => _entities.Select(it =>
        new Entry(it.From, _parents[it.From], it.Parts.Where(static part => part.Schema is not null).Select(static part => (part.Schema!, part.Value!)).OrderBy(static part => part.Item1.Name, StringComparer.Ordinal)));

    public bool Contains(Entity entity) => _parents.ContainsKey(entity);

    /// <summary>One of its entities is attached to another, directly or not.</summary>
    public bool IsUnder(Entity entity, Entity above)
    {
        while (_parents.TryGetValue(entity, out entity))
        {
            if (entity == above)
                return true;
        }

        return false;
    }

    /// <summary>Another one, that can be changed without this.</summary>
    public EntityCopy Clone()
    {
        var copy = new EntityCopy(_world, Parent);
        copy.Append(this);
        return copy;
    }

    private EntityCopy(World world, Entity parent) => (_world, Parent) = (world, parent);

    /// <summary>Attaches the entities of another one.</summary>
    public void Append(EntityCopy other)
    {
        foreach (var (entity, parts) in other._entities)
        {
            _entities.Add((entity, [.. parts.Select(static part => part with { Value = RuntimeHelpers.GetObjectValue(part.Value) })]));
            _parents[entity] = other._parents[entity];
            Places[entity] = other.Places[entity];
        }
    }

    public void Remove(IEnumerable<Entity> entities)
    {
        foreach (var entity in entities)
        {
            _entities.RemoveAll(it => it.From == entity);
            _parents.Remove(entity);
            Places.Remove(entity);
        }
    }

    /// <summary>Gives one of its entities a component, or takes it away for null.</summary>
    public void Set(Entity entity, ComponentSchema schema, object? value)
    {
        var parts = _entities.Find(it => it.From == entity).Parts;
        parts.RemoveAll(part => part.Schema == schema);
        if (value is not null)
            parts.Add(new Part(schema.Component, schema, RuntimeHelpers.GetObjectValue(value), []));
    }

    /// <summary>Changes a field of a component.</summary>
    public void Set(ComponentField field, object? value)
    {
        if (_entities.Find(it => it.From == field.Entity).Parts.Find(part => part.Schema == field.Schema).Value is { } component)
            field.Info.SetValue(component, value);
    }

    // ── In the world ───────────────────────────────────────────────────────────

    /// <summary>Makes new entities, which refer to each other where the old ones did.</summary>
    /// <returns>Those in the order of <see cref="Sources"/>.</returns>
    public Entity[] Paste(World world)
    {
        var made = new Entity[_entities.Count];
        for (var i = 0; i < made.Length; i++)
            made[i] = world.Spawn();
        PutInto(world, made);
        return made;
    }

    /// <summary>Gives the entities it was made from their components again.</summary>
    public void Restore(World world) => PutInto(world, [.. Sources]);

    private void PutInto(World world, Entity[] entities)
    {
        var meant = new Dictionary<Entity, Entity>();
        for (var i = 0; i < entities.Length; i++)
            meant[_entities[i].From] = entities[i];
        for (var i = 0; i < entities.Length; i++)
        {
            foreach (var part in _entities[i].Parts)
            {
                if (part.Schema is { } schema)
                    new ComponentSwitch(world, entities[i], schema).Apply(part.Value);
                else
                    world.Add(entities[i], part.Id, part.Bytes);
                Rename(world, entities[i], part.Id, meant);
            }

            if (world.TryGet<Parent>(entities[i], out var parent) && !world.IsAlive(parent.Value))
                world.Remove<Parent>(entities[i]);
        }
    }

    private static void Rename(World world, Entity entity, int id, Dictionary<Entity, Entity> meant)
    {
        var offsets = ComponentRegistry.Info(id).EntityOffsets;
        if (offsets.Length == 0)
            return;
        var bytes = world.Bytes(entity, id).ToArray();
        foreach (var offset in offsets)
        {
            ref var reference = ref MemoryMarshal.AsRef<Entity>(bytes.AsSpan(offset));
            reference = meant.GetValueOrDefault(reference, reference);
        }

        world.Add(entity, id, bytes);
    }
}
