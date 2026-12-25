using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// Entities to spawn copies of (docs/engine/ecs.md#prefabs): a tree, or a whole world's content, captured from a <see cref="World"/>
/// they were built in the usual way. The components are kept column by column as chunks have them, so that spawning is a few block
/// copies however many entities it makes. Never changes, does not refer to the world it came from, and can be spawned in any.
/// </summary>
public sealed unsafe class Prefab
{
    private Prefab(List<PrefabPart> parts, int count, int root)
    {
        Parts = parts;
        Count = count;
        Root = root;
    }

    /// <summary>Entities in one copy.</summary>
    public int Count { get; }

    /// <summary>Whether everything in it hangs from one entity: the one <see cref="World.Spawn(Prefab)"/> returns, and that can be placed.</summary>
    public bool HasRoot => Root >= 0;

    /// <summary>The number of the root within a copy; -1 when there is none or more than one.</summary>
    internal int Root { get; }

    internal List<PrefabPart> Parts { get; }

    /// <summary>Captures an entity and everything attached to it. What the entity itself is attached to is left out.</summary>
    public static Prefab Capture(World world, Entity root)
    {
        world.ThrowIfIterating();
        if (!world.IsAlive(root))
            throw new ArgumentException($"Entity {root} is not alive.", nameof(root));
        world.Hierarchy.Update();
        var entities = new List<Entity> { root };
        for (var i = 0; i < entities.Count; i++)
        {
            foreach (var child in world.Hierarchy.ChildrenOf(entities[i]))
            {
                if (!world.Has<Generated>(child))
                    entities.Add(child);
            }
        }

        return Capture(world, entities, root, out _);
    }

    /// <summary>Captures some entities of a world. What they refer to beside them is left out.</summary>
    internal static Prefab Capture(World world, List<Entity> entities) => Capture(world, entities, default, out _);

    /// <summary>Captures every entity of a world, such as one a part of a level was built in.</summary>
    public static Prefab Capture(World world) => Capture(world, out _);

    /// <inheritdoc cref="Capture(World)"/>
    /// <param name="numbers">Gets the number that each entity has in the prefab.</param>
    internal static Prefab Capture(World world, out Dictionary<Entity, int> numbers)
    {
        world.ThrowIfIterating();
        var entities = new List<Entity>(world.EntityCount);
        var root = Entity.Null;
        var roots = 0;
        foreach (var archetype in world.Archetypes)
        {
            if (archetype.Has(ComponentType<Generated>.Id))
                continue;
            for (var i = 0; i < archetype.ChunkCount; i++)
            {
                foreach (var entity in new ReadOnlySpan<Entity>(archetype.Chunks[i].Entities, archetype.Chunks[i].Count))
                {
                    entities.Add(entity);
                    if (world.TryGet<Parent>(entity, out var parent) && world.IsAlive(parent.Value))
                        continue;
                    root = entity;
                    roots++;
                }
            }
        }

        return Capture(world, entities, roots == 1 ? root : default, out numbers);
    }

    private static Prefab Capture(World world, List<Entity> entities, Entity root, out Dictionary<Entity, int> numbers)
    {
        // Entities with the same components become one part; numbers within a copy go part by part.
        var groups = new List<(Archetype Archetype, bool Detached, List<Entity> Entities)>();
        foreach (var entity in entities)
        {
            var archetype = world.Locate(entity, out _).Archetype;
            var detached = entity == root && archetype.Has(ComponentType<Parent>.Id);
            var group = groups.FindIndex(group => group.Archetype == archetype && group.Detached == detached);
            if (group < 0)
            {
                group = groups.Count;
                groups.Add((archetype, detached, []));
            }

            groups[group].Entities.Add(entity);
        }

        numbers = new Dictionary<Entity, int>(entities.Count);
        foreach (var group in groups)
        {
            foreach (var entity in group.Entities)
                numbers.Add(entity, numbers.Count);
        }

        var parts = new List<PrefabPart>(groups.Count);
        foreach (var group in groups)
            parts.Add(CapturePart(world, group.Archetype, group.Detached, group.Entities, numbers));
        return new Prefab(parts, entities.Count, root.IsNull ? -1 : numbers[root]);
    }

    private static PrefabPart CapturePart(World world, Archetype archetype, bool detached, List<Entity> entities, Dictionary<Entity, int> numbers)
    {
        var ids = new List<int>(archetype.Ids);
        if (detached)
            ids.Remove(ComponentType<Parent>.Id);

        var columns = new byte[ids.Count][];
        var references = new List<PrefabReference>();
        for (var column = 0; column < columns.Length; column++)
        {
            ref readonly var info = ref ComponentRegistry.Info(ids[column]);
            var size = info.Size;
            var data = columns[column] = new byte[size * entities.Count];
            if (size == 0)
                continue;
            for (var i = 0; i < entities.Count; i++)
            {
                var chunk = world.Locate(entities[i], out var row);
                var source = chunk.Data + chunk.Offsets[archetype.ColumnOf(ids[column])] + (row * size);
                new ReadOnlySpan<byte>(source, size).CopyTo(data.AsSpan(i * size));
            }

            foreach (var offset in info.EntityOffsets)
            {
                var targets = new int[entities.Count];
                for (var i = 0; i < targets.Length; i++)
                {
                    ref var target = ref MemoryMarshal.AsRef<Entity>(data.AsSpan((i * size) + offset));
                    targets[i] = numbers.GetValueOrDefault(target, -1);
                    target = default; // one outside the prefab means nothing in another world
                }

                references.Add(new PrefabReference(column, offset, targets));
            }
        }

        return new PrefabPart([.. ids], columns, [.. references], entities.Count, numbers[entities[0]]);
    }

    /// <summary>Gives its entities the next version of the components in <paramref name="swaps"/>, as <see cref="World.Swap"/> does.</summary>
    internal void Swap(IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        for (var i = 0; i < Parts.Count; i++)
        {
            if (Array.Exists(Parts[i].Ids, swaps.ContainsKey))
                Parts[i] = Swap(Parts[i], swaps);
        }
    }

    private static PrefabPart Swap(PrefabPart part, IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        var ids = World.SwappedIds(part.Ids, swaps);
        var columns = new byte[ids.Length][];
        var references = new List<PrefabReference>();
        for (var column = 0; column < part.Ids.Length; column++)
        {
            var swap = swaps.GetValueOrDefault(part.Ids[column]);
            var id = swap?.To ?? part.Ids[column];
            if (id < 0)
                continue;
            var target = Array.IndexOf(ids, id);
            var old = part.Columns[column];
            var data = old;
            if (swap is not null)
            {
                var (size, newSize) = (old.Length / part.Count, ComponentRegistry.Info(id).Size);
                data = new byte[newSize * part.Count];
                for (var i = 0; i < part.Count && newSize > 0; i++)
                    swap.Convert(old.AsSpan(i * size, size), data.AsSpan(i * newSize, newSize));
            }

            columns[target] = data;
            foreach (var reference in part.References)
            {
                if (reference.Column != column)
                    continue;
                if (swap is null)
                    references.Add(reference with { Column = target });
                else if (swap.EntityOffsets.TryGetValue(reference.Offset, out var offset))
                    references.Add(reference with { Column = target, Offset = offset });
            }
        }

        return part with { Ids = ids, Columns = columns, References = [.. references] };
    }
}

/// <summary>The entities of a prefab that have the same components.</summary>
/// <param name="Ids">Component ids, ascending.</param>
/// <param name="Columns">The components, by column as in <paramref name="Ids"/>; empty for a tag.</param>
/// <param name="References">Entity fields to fill in.</param>
/// <param name="Count">Entities.</param>
/// <param name="First">The number of the first within a copy; the others follow it.</param>
internal sealed record PrefabPart(int[] Ids, byte[][] Columns, PrefabReference[] References, int Count, int First);

/// <summary>An <see cref="Entity"/> field of a component.</summary>
/// <param name="Column">Its column.</param>
/// <param name="Offset">Where it is in the component.</param>
/// <param name="Targets">By entity of the part: the number of the one it names, -1 for null.</param>
internal sealed record PrefabReference(int Column, int Offset, int[] Targets);
