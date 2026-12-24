namespace MainframeEngine.Ecs;

/// <summary>The entities of a world in groups that belong together: what is attached to each other, or refers to each other.</summary>
internal static unsafe class EntityGroups
{
    /// <summary>The groups, in the order of the world's archetypes. <see cref="Generated"/> entities are left out.</summary>
    public static List<List<Entity>> Of(World world)
    {
        world.ThrowIfIterating();
        var entities = new List<Entity>(world.EntityCount);
        var numbers = new Dictionary<Entity, int>(world.EntityCount);
        foreach (var archetype in world.Archetypes)
        {
            if (archetype.Has(ComponentType<Generated>.Id))
                continue;
            for (var i = 0; i < archetype.ChunkCount; i++)
            {
                foreach (var entity in new ReadOnlySpan<Entity>(archetype.Chunks[i].Entities, archetype.Chunks[i].Count))
                {
                    numbers.Add(entity, entities.Count);
                    entities.Add(entity);
                }
            }
        }

        // Each points to one of its group with a lower number, or to itself.
        var leaders = new int[entities.Count];
        for (var i = 0; i < leaders.Length; i++)
            leaders[i] = i;
        foreach (var archetype in world.Archetypes)
        {
            if (archetype.Has(ComponentType<Generated>.Id))
                continue;
            for (var column = 0; column < archetype.Ids.Length; column++)
            {
                foreach (var offset in ComponentRegistry.Info(archetype.Ids[column]).EntityOffsets)
                {
                    for (var i = 0; i < archetype.ChunkCount; i++)
                        Join(archetype.Chunks[i], column, archetype.Sizes[column], offset);
                }
            }
        }

        var groups = new List<List<Entity>>();
        var groupOf = new int[entities.Count];
        for (var i = 0; i < entities.Count; i++)
        {
            var leader = LeaderOf(i);
            if (leader == i)
            {
                groupOf[i] = groups.Count;
                groups.Add([]);
            }

            groups[groupOf[leader]].Add(entities[i]);
        }

        return groups;

        void Join(Chunk chunk, int column, int size, int offset)
        {
            for (var row = 0; row < chunk.Count; row++)
            {
                var target = *(Entity*)(chunk.Data + chunk.Offsets[column] + (row * size) + offset);
                if (!numbers.TryGetValue(target, out var other))
                    continue;
                var (a, b) = (LeaderOf(numbers[chunk.Entities[row]]), LeaderOf(other));
                leaders[Math.Max(a, b)] = Math.Min(a, b);
            }
        }

        int LeaderOf(int number)
        {
            while (leaders[number] != number)
                number = leaders[number] = leaders[leaders[number]];
            return number;
        }
    }
}
