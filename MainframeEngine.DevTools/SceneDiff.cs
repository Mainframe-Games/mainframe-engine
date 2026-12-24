using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>What a changed scene file did to entities that stand in the world.</summary>
internal readonly record struct SceneChanges(int Changed, int Added, int Removed)
{
    public static SceneChanges operator +(SceneChanges a, SceneChanges b) => new(a.Changed + b.Changed, a.Added + b.Added, a.Removed + b.Removed);

    public override string ToString() => this == default ? "nothing that stands in the world is different" : $"{Changed} entities changed, {Added} added, {Removed} removed";
}

/// <summary>
/// Brings the entities of a scene up to date with its changed file (docs/assets/hot-reload.md#scenes): the difference between the file before and the file now is
/// applied, so that everything else about them stays as the game made it.
/// </summary>
internal static class SceneDiff
{
    /// <param name="world">The world they stand in.</param>
    /// <param name="live">They. Their scene has its new content already; they are brought in line with it here.</param>
    /// <param name="before">The scene as it was when they were spawned, or last brought up to date.</param>
    public static SceneChanges Apply(World world, SceneEntities live, EntityScene before)
    {
        var now = live.Scene!;
        using var scratch = new World();
        var (old, fresh) = (new Entity[before.Prefab.Count], new Entity[now.Prefab.Count]);
        scratch.Spawn(before.Prefab, old);
        scratch.Spawn(now.Prefab, fresh);

        // Who is who: by the names of the file, or by the place among those without one.
        var oldKeys = Keys(scratch, before, old);
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < oldKeys.Length; i++)
            numbers[oldKeys[i]] = i;
        var freshKeys = Keys(scratch, now, fresh);
        var entities = new Entity[fresh.Length]; // in the world, by their number now
        var origins = new int[fresh.Length];     // their number before; -1 for a new one
        var successors = new Dictionary<Entity, Entity>(fresh.Length);
        var meant = new Dictionary<Entity, Entity>(fresh.Length);
        for (var i = 0; i < fresh.Length; i++)
        {
            origins[i] = numbers.Remove(freshKeys[i], out var origin) ? origin : -1;
            entities[i] = origins[i] < 0 ? world.Spawn() : live.Numbered[origin];
            if (origins[i] >= 0)
                successors[old[origin]] = fresh[i];
            meant[fresh[i]] = entities[i];
        }

        var changes = new SceneChanges(0, 0, 0);
        for (var i = 0; i < fresh.Length; i++)
        {
            if (origins[i] < 0)
            {
                foreach (var schema in Schemas(scratch, fresh[i]))
                    schema.Copy(scratch, fresh[i], world, entities[i], meant);
                if (scratch.TryGet<Parent>(fresh[i], out var above)) // no schema: files have it as "parent"
                    world.Add(entities[i], new Parent(meant[above.Value]));
            }
            else if (world.IsAlive(entities[i]) && Change(scratch, old[origins[i]], fresh[i], successors, world, entities[i], meant))
            {
                changes += new SceneChanges(1, 0, 0);
            }
        }

        for (var i = 0; i < fresh.Length; i++)
        {
            if (origins[i] >= 0 || !world.IsAlive(entities[i]))
                continue;
            // What the game despawned stays away, also with something new attached to it.
            if (world.TryGet<Parent>(entities[i], out var parent) && !world.IsAlive(parent.Value))
                world.Hierarchy.Despawn(entities[i]);
            else
                changes += new SceneChanges(0, 1, 0);
        }

        foreach (var gone in numbers.Values)
        {
            var entity = live.Numbered[gone];
            if (!world.IsAlive(entity))
                continue;
            world.Hierarchy.Despawn(entity);
            changes += new SceneChanges(0, 0, 1);
        }

        live.Update(entities);
        return changes;
    }

    private static bool Change(World scratch, Entity old, Entity fresh, Dictionary<Entity, Entity> successors, World world, Entity entity, Dictionary<Entity, Entity> meant)
    {
        var changed = false;
        foreach (var schema in Schemas(scratch, fresh))
        {
            if (!scratch.Has(old, schema.Component))
            {
                schema.Copy(scratch, fresh, world, entity, meant);
                changed = true;
            }
            else if (world.Has(entity, schema.Component)) // else the game took it away
            {
                changed |= schema.CopyChanges(scratch, fresh, old, successors, world, entity, meant) > 0;
            }
        }

        foreach (var schema in Schemas(scratch, old))
        {
            if (!scratch.Has(fresh, schema.Component))
                changed |= schema.Remove(world, entity);
        }

        var parent = scratch.TryGet<Parent>(fresh, out var above) ? above.Value : default;
        var before = scratch.TryGet<Parent>(old, out var oldAbove) ? successors.GetValueOrDefault(oldAbove.Value, oldAbove.Value) : default;
        if (parent == before)
            return changed;
        if (parent.IsNull)
            world.Remove<Parent>(entity);
        else if (world.IsAlive(meant[parent]))
            world.Add(entity, new Parent(meant[parent]));
        return true;
    }

    private static ComponentSchema[] Schemas(World world, Entity entity) =>
        [.. world.Locate(entity, out _).Archetype.Ids.Select(static id => ComponentSchemas.Find(ComponentRegistry.Info(id).Type)).OfType<ComponentSchema>()];

    // An entity without a name is the n-th of its kind (the same components) under its parent: another kind put before it does not turn it into something else.
    private static string[] Keys(World world, EntityScene scene, Entity[] entities)
    {
        var keys = new string[entities.Length];
        foreach (var (id, number) in scene.Ids)
            keys[number] ??= id;
        var numbers = new Dictionary<Entity, int>(entities.Length);
        for (var i = 0; i < entities.Length; i++)
            numbers[entities[i]] = i;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var number in scene.Order)
            Key(number);
        for (var i = 0; i < keys.Length; i++)
            Key(i);
        return keys;

        string Key(int number)
        {
            if (keys[number] is { } known)
                return known;
            var above = world.TryGet<Parent>(entities[number], out var parent) && numbers.TryGetValue(parent.Value, out var at) ? Key(at) : "";
            var kind = $"{above}/#{string.Join('+', Schemas(world, entities[number]).Select(static schema => schema.Name))}";
            var count = counts[kind] = counts.GetValueOrDefault(kind) + 1;
            return keys[number] = $"{kind}#{count}";
        }
    }
}
