using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <content>Spawning copies of a <see cref="Prefab"/>.</content>
public sealed unsafe partial class World
{
    private Entity[] _spawned = []; // the entities of the copies being made, by copy, then by number within it

    /// <summary>Creates one copy of a prefab as it was captured.</summary>
    /// <returns>Its root; <see cref="Entity.Null"/> for a prefab without one.</returns>
    public Entity Spawn(Prefab prefab) => Spawn(prefab, default(WorldCell));

    /// <summary>Creates one copy, and gives its entities by their number in the prefab.</summary>
    internal void Spawn(Prefab prefab, Span<Entity> entities)
    {
        SpawnCopies(prefab, 1, default, default);
        _spawned.AsSpan(0, prefab.Count).CopyTo(entities);
    }

    /// <summary>Creates one copy of a prefab in another part of the world: <paramref name="cell"/> is added to every <see cref="WorldCell"/> in it.</summary>
    /// <returns>Its root; <see cref="Entity.Null"/> for a prefab without one.</returns>
    public Entity Spawn(Prefab prefab, WorldCell cell)
    {
        SpawnCopies(prefab, 1, cell, default);
        return prefab.HasRoot ? _spawned[prefab.Root] : default;
    }

    /// <summary>Creates one copy of a prefab with its root at <paramref name="place"/>, instead of where it was captured.</summary>
    /// <returns>Its root.</returns>
    public Entity Spawn(Prefab prefab, in LocalTransform place)
    {
        var root = default(Entity);
        Spawn(prefab, new ReadOnlySpan<LocalTransform>(in place), new Span<Entity>(ref root));
        return root;
    }

    /// <summary>As <see cref="Spawn(Prefab, in LocalTransform)"/>, for a prefab on the canvas.</summary>
    /// <returns>Its root.</returns>
    public Entity Spawn(Prefab prefab, in LocalTransform2D place)
    {
        var root = default(Entity);
        Spawn(prefab, new ReadOnlySpan<LocalTransform2D>(in place), new Span<Entity>(ref root));
        return root;
    }

    /// <summary>Creates a copy of a prefab with its root at each of <paramref name="places"/>, much faster than one by one.</summary>
    /// <param name="prefab">What to copy. It must have one root, with a <see cref="LocalTransform"/>.</param>
    /// <param name="places">Where the roots go.</param>
    /// <param name="roots">Gets the roots, in the order of the places; may be left empty.</param>
    public void Spawn(Prefab prefab, ReadOnlySpan<LocalTransform> places, Span<Entity> roots = default) => SpawnAt(prefab, places, roots);

    /// <summary>As <see cref="Spawn(Prefab, ReadOnlySpan{LocalTransform}, Span{Entity})"/>, for a prefab on the canvas.</summary>
    /// <param name="prefab">What to copy. It must have one root, with a <see cref="LocalTransform2D"/>.</param>
    /// <param name="places">Where the roots go.</param>
    /// <param name="roots">Gets the roots, in the order of the places; may be left empty.</param>
    public void Spawn(Prefab prefab, ReadOnlySpan<LocalTransform2D> places, Span<Entity> roots = default) => SpawnAt(prefab, places, roots);

    private void SpawnAt<T>(Prefab prefab, ReadOnlySpan<T> places, Span<Entity> roots)
        where T : unmanaged
    {
        if (!roots.IsEmpty && roots.Length < places.Length)
            throw new ArgumentException("There are more places than room for roots.", nameof(roots));
        ThrowIfNotPlaceable<T>(prefab);
        SpawnCopies(prefab, places.Length, default, default);
        for (var copy = 0; copy < places.Length; copy++)
        {
            var root = _spawned[(copy * prefab.Count) + prefab.Root];
            Place(root, places[copy]);
            if (!roots.IsEmpty)
                roots[copy] = root;
        }
    }

    internal static void ThrowIfNotPlaceable<T>(Prefab prefab)
        where T : unmanaged
    {
        if (!prefab.HasRoot)
            throw new ArgumentException("The prefab has no single root to place. Spawn it as it is, or in a world cell.", nameof(prefab));
        foreach (var part in prefab.Parts)
        {
            if (prefab.Root >= part.First && prefab.Root < part.First + part.Count && !part.Ids.Contains(ComponentType<T>.Id))
                throw new ArgumentException($"The prefab's root has no {typeof(T).Name} to place it with.", nameof(prefab));
        }
    }

    /// <summary>Makes the copy a command buffer recorded, whose root it reserved.</summary>
    internal void ApplySpawn<T>(Prefab prefab, Entity root, in T place)
        where T : unmanaged
    {
        if (!IsReserved(root))
            return;
        SpawnCopies(prefab, 1, default, root);
        Place(root, place);
    }

    private void Place<T>(Entity root, in T place)
        where T : unmanaged
    {
        ref var record = ref _records[root.Index];
        SetNew(record.Chunk!, record.Row, place);
    }

    /// <summary>Creates the entities of the copies and leaves them in <see cref="_spawned"/>.</summary>
    private void SpawnCopies(Prefab prefab, int copies, WorldCell cell, Entity root)
    {
        ThrowIfDisposed();
        ThrowIfIterating();
        var count = checked(prefab.Count * copies);
        if (_spawned.Length < count)
            _spawned = new Entity[Math.Max(count, _spawned.Length * 2)];
        TakeIndices(_spawned.AsSpan(0, count), root.IsNull ? -1 : prefab.Root, root);

        foreach (var part in prefab.Parts)
        {
            var archetype = GetArchetype(part.Ids);
            var left = part.Count * copies;
            for (var done = 0; left > 0;)
            {
                var chunk = archetype.ChunkCount > 0 ? archetype.Chunks[archetype.ChunkCount - 1] : null;
                if (chunk is null || chunk.Count == chunk.Capacity)
                    chunk = AddChunk(archetype);
                var row = chunk.Count;
                var rows = Math.Min(left, chunk.Capacity - row);
                chunk.MarkAll(_changeTick);
                FillRows(prefab, part, chunk, row, rows, done, cell);
                chunk.Count += rows;
                archetype.EntityCount += rows;
                done += rows;
                left -= rows;
            }
        }

        _structureVersion++;
        _entityCount += count;
        _structuralChanges += count;
    }

    /// <summary>As many <see cref="TakeIndex"/> as there is room for; the one at <paramref name="known"/> is taken already.</summary>
    private void TakeIndices(Span<Entity> entities, int known, Entity taken)
    {
        if (_records.Length - _recordCount < entities.Length)
            Array.Resize(ref _records, Math.Max(_recordCount + entities.Length, _records.Length * 2));
        for (var i = 0; i < entities.Length; i++)
        {
            if (i == known)
            {
                entities[i] = taken;
                continue;
            }

            var index = TakeIndex();
            entities[i] = new Entity(index, _records[index].Generation);
        }
    }

    /// <summary>Fills rows of one chunk with a part's entities, going through them again for every copy.</summary>
    /// <param name="prefab">The prefab.</param>
    /// <param name="part">Its part.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="row">Its first row to fill.</param>
    /// <param name="rows">How many.</param>
    /// <param name="done">Entities of the part that are in other chunks already.</param>
    /// <param name="cell">Added to world cells.</param>
    private void FillRows(Prefab prefab, PrefabPart part, Chunk chunk, int row, int rows, int done, WorldCell cell)
    {
        var sizes = chunk.Archetype.Sizes;
        for (var column = 0; column < sizes.Length; column++)
        {
            var size = sizes[column];
            if (size > 0)
                Repeat(part.Columns[column], done % part.Count * size, new Span<byte>(chunk.Data + chunk.Offsets[column] + (row * size), rows * size));
        }

        if (cell != default && chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id) is >= 0 and var cells)
        {
            foreach (ref var value in new Span<WorldCell>((WorldCell*)(chunk.Data + chunk.Offsets[cells]) + row, rows))
                value = new WorldCell(value.X + cell.X, value.Y + cell.Y, value.Z + cell.Z);
        }

        // One run of rows per copy, or per part of one.
        for (var end = row + rows; row < end;)
        {
            var (copy, first) = Math.DivRem(done, part.Count);
            var run = Math.Min(part.Count - first, end - row);
            var entities = _spawned.AsSpan(copy * prefab.Count, prefab.Count);
            var own = entities.Slice(part.First + first, run);
            own.CopyTo(new Span<Entity>(chunk.Entities + row, run));
            for (var i = 0; i < own.Length; i++)
            {
                ref var record = ref _records[own[i].Index];
                record.Chunk = chunk;
                record.Row = row + i;
            }

            foreach (var reference in part.References)
            {
                var size = sizes[reference.Column];
                var field = chunk.Data + chunk.Offsets[reference.Column] + (row * size) + reference.Offset;
                foreach (var target in reference.Targets.AsSpan(first, run))
                {
                    if (target >= 0)
                        Unsafe.WriteUnaligned(field, entities[target]);
                    field += size;
                }
            }

            row += run;
            done += run;
        }
    }

    /// <summary>Fills <paramref name="target"/> with <paramref name="pattern"/> over and over, starting <paramref name="phase"/> bytes into it.</summary>
    private static void Repeat(ReadOnlySpan<byte> pattern, int phase, Span<byte> target)
    {
        var tail = pattern[phase..];
        if (tail.Length >= target.Length)
        {
            tail[..target.Length].CopyTo(target);
            return;
        }

        tail.CopyTo(target);
        var head = Math.Min(phase, target.Length - tail.Length);
        pattern[..head].CopyTo(target[tail.Length..]);

        // One period is there: go on with what is, up to a length that stays in the first cache.
        var filled = tail.Length + head;
        var block = filled;
        while (filled < target.Length)
        {
            var length = Math.Min(block, target.Length - filled);
            target[..length].CopyTo(target[filled..]);
            filled += length;
            if (block == filled - length && block < 8 * 1024)
                block = filled;
        }
    }
}
