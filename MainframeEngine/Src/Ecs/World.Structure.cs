using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <content>Structural changes: spawn, despawn, add and remove, and the archetype and chunk bookkeeping under them.</content>
public sealed unsafe partial class World
{
    /// <summary>Creates an entity with no components.</summary>
    public Entity Spawn() => Create(_empty, out _, out _);

    /// <summary>Creates an entity with one component.</summary>
    /// <typeparam name="T1">The component or tag type.</typeparam>
    public Entity Spawn<T1>(in T1 c1)
        where T1 : unmanaged
    {
        var entity = Create(GetArchetypeSorting([ComponentType<T1>.Id]), out var chunk, out var row);
        Write(chunk, row, c1);
        return entity;
    }

    /// <summary>Creates an entity with two components of different types.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    public Entity Spawn<T1, T2>(in T1 c1, in T2 c2)
        where T1 : unmanaged
        where T2 : unmanaged
    {
        var entity = Create(GetArchetypeSorting([ComponentType<T1>.Id, ComponentType<T2>.Id]), out var chunk, out var row);
        Write(chunk, row, c1);
        Write(chunk, row, c2);
        return entity;
    }

    /// <summary>Creates an entity with three components of different types.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    public Entity Spawn<T1, T2, T3>(in T1 c1, in T2 c2, in T3 c3)
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
    {
        var archetype = GetArchetypeSorting([ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id]);
        var entity = Create(archetype, out var chunk, out var row);
        Write(chunk, row, c1);
        Write(chunk, row, c2);
        Write(chunk, row, c3);
        return entity;
    }

    /// <summary>Creates an entity with four components of different types.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    /// <typeparam name="T4">Another one.</typeparam>
    public Entity Spawn<T1, T2, T3, T4>(in T1 c1, in T2 c2, in T3 c3, in T4 c4)
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
        where T4 : unmanaged
    {
        var archetype = GetArchetypeSorting(
            [ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id, ComponentType<T4>.Id]);
        var entity = Create(archetype, out var chunk, out var row);
        Write(chunk, row, c1);
        Write(chunk, row, c2);
        Write(chunk, row, c3);
        Write(chunk, row, c4);
        return entity;
    }

    /// <summary>
    /// Removes the entity and its components. Every handle to it stops being alive; its index is reused by a later
    /// spawn with a new generation. The last entity of the archetype takes the freed row, so chunks stay full.
    /// </summary>
    public void Despawn(Entity entity)
    {
        ref var record = ref Record(entity);
        ThrowIfIterating();
        RemoveRow(record.Chunk!, record.Row);
        FreeIndex(entity.Index);
        _entityCount--;
    }

    /// <summary>
    /// Gives the entity a <typeparamref name="T"/>, moving it to the archetype that has it; when it already has one,
    /// overwrites the value in place.
    /// </summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public void Add<T>(Entity entity, in T value = default)
        where T : unmanaged
    {
        ref var record = ref Record(entity);
        var id = ComponentType<T>.Id;
        var source = record.Chunk!.Archetype;
        if (!source.Has(id))
        {
            ThrowIfIterating();
            var target = source.GetWithAdded(id) ?? LinkWithAdded(source, id);
            Move(ref record, target);
        }

        Write(record.Chunk!, record.Row, value);
    }

    /// <summary>Takes the entity's <typeparamref name="T"/> away, moving it to the archetype without it; false when it had none.</summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public bool Remove<T>(Entity entity)
        where T : unmanaged
    {
        ref var record = ref Record(entity);
        var id = ComponentType<T>.Id;
        var source = record.Chunk!.Archetype;
        if (!source.Has(id))
            return false;

        ThrowIfIterating();
        var target = source.GetWithRemoved(id) ?? LinkWithRemoved(source, id);
        Move(ref record, target);
        return true;
    }

    internal void ThrowIfIterating()
    {
        if (_iterations > 0)
        {
            throw new InvalidOperationException(
                "Spawn, Despawn, Add and Remove move rows between chunks, so they cannot run while a query is being iterated. "
                + "Collect the changes during the loop and apply them after it.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Write<T>(Chunk chunk, int row, in T value)
        where T : unmanaged
    {
        if (ComponentType<T>.IsTag)
            return;
        var column = chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        chunk.Ticks[column] = _changeTick;
        ((T*)(chunk.Data + chunk.Archetype.Offsets[column]))[row] = value;
    }

    private Entity Create(Archetype archetype, out Chunk chunk, out int row)
    {
        ThrowIfDisposed();
        ThrowIfIterating();
        var index = TakeIndex();
        chunk = AddRow(archetype, out row);
        ref var record = ref _records[index];
        record.Chunk = chunk;
        record.Row = row;
        var entity = new Entity(index, record.Generation);
        chunk.Entities[row] = entity;
        _entityCount++;
        return entity;
    }

    /// <summary>An entity index off the free list, or a new one, with its generation set.</summary>
    private int TakeIndex()
    {
        int index;
        if (_firstFree >= 0)
        {
            index = _firstFree;
            _firstFree = _records[index].Row;
        }
        else
        {
            if (_recordCount == _records.Length)
                Array.Resize(ref _records, _records.Length * 2);
            index = _recordCount++;
            _records[index].Generation = 1;
        }

        return index;
    }

    /// <summary>Retires an index: every handle to it stops being alive, and a later spawn reuses it.</summary>
    private void FreeIndex(int index)
    {
        ref var record = ref _records[index];
        record.Chunk = null;
        record.Row = _firstFree;
        record.Generation = record.Generation == uint.MaxValue ? 1 : record.Generation + 1;
        _firstFree = index;
    }

    /// <summary>Moves the entity's row to <paramref name="target"/>, copying the components both archetypes have.</summary>
    private void Move(ref EntityRecord record, Archetype target)
    {
        var sourceChunk = record.Chunk!;
        var sourceRow = record.Row;
        var source = sourceChunk.Archetype;
        var targetChunk = AddRow(target, out var targetRow);
        targetChunk.Entities[targetRow] = sourceChunk.Entities[sourceRow];

        // Both id lists ascend: walk them together.
        var s = 0;
        var t = 0;
        while (s < source.Ids.Length && t < target.Ids.Length)
        {
            if (source.Ids[s] < target.Ids[t])
            {
                s++;
            }
            else if (source.Ids[s] > target.Ids[t])
            {
                t++;
            }
            else
            {
                var size = source.Sizes[s];
                if (size > 0)
                {
                    Unsafe.CopyBlockUnaligned(
                        targetChunk.Data + target.Offsets[t] + (targetRow * size),
                        sourceChunk.Data + source.Offsets[s] + (sourceRow * size),
                        (uint)size);
                }

                s++;
                t++;
            }
        }

        RemoveRow(sourceChunk, sourceRow);
        record.Chunk = targetChunk;
        record.Row = targetRow;
    }

    private Chunk AddRow(Archetype archetype, out int row)
    {
        Chunk chunk;
        if (archetype.ChunkCount > 0 && archetype.Chunks[archetype.ChunkCount - 1].Count < archetype.Capacity)
        {
            chunk = archetype.Chunks[archetype.ChunkCount - 1];
        }
        else
        {
            if (!_chunkPool.TryPop(out chunk!))
                chunk = new Chunk { Data = Chunk.AllocateMemory() };
            if (archetype.ChunkCount == archetype.Chunks.Length)
                Array.Resize(ref archetype.Chunks, archetype.Chunks.Length * 2);
            chunk.Archetype = archetype;
            chunk.IndexInArchetype = archetype.ChunkCount;
            chunk.Count = 0;
            if (chunk.Ticks.Length < archetype.Ids.Length)
                chunk.Ticks = new uint[archetype.Ids.Length];
            archetype.Chunks[archetype.ChunkCount++] = chunk;
        }

        // A new row is a change to every column of its chunk.
        chunk.MarkAll(_changeTick);
        row = chunk.Count++;
        archetype.EntityCount++;
        return chunk;
    }

    /// <summary>
    /// Frees a row by moving the archetype's last row into it (and repointing that entity's record), then returns an
    /// emptied last chunk to the pool.
    /// </summary>
    private void RemoveRow(Chunk chunk, int row)
    {
        var archetype = chunk.Archetype;
        var last = archetype.Chunks[archetype.ChunkCount - 1];
        var lastRow = last.Count - 1;
        if (chunk != last || row != lastRow)
        {
            var moved = last.Entities[lastRow];
            chunk.Entities[row] = moved;
            for (var column = 0; column < archetype.Ids.Length; column++)
            {
                var size = archetype.Sizes[column];
                if (size == 0)
                    continue;
                var offset = archetype.Offsets[column];
                Unsafe.CopyBlockUnaligned(chunk.Data + offset + (row * size), last.Data + offset + (lastRow * size), (uint)size);
            }

            ref var movedRecord = ref _records[moved.Index];
            movedRecord.Chunk = chunk;
            movedRecord.Row = row;
            chunk.MarkAll(_changeTick);
        }

        last.Count--;
        archetype.EntityCount--;
        if (last.Count == 0)
        {
            archetype.Chunks[--archetype.ChunkCount] = null!;
            last.Archetype = null!;
            _chunkPool.Push(last);
        }
    }

    private Archetype LinkWithAdded(Archetype source, int id)
    {
        if (source.Ids.Length >= MaxComponentsPerEntity)
            throw new InvalidOperationException($"An entity can have at most {MaxComponentsPerEntity} components.");
        Span<int> ids = stackalloc int[source.Ids.Length + 1];
        var count = 0;
        var placed = false;
        foreach (var existing in source.Ids)
        {
            if (!placed && id < existing)
            {
                ids[count++] = id;
                placed = true;
            }

            ids[count++] = existing;
        }

        if (!placed)
            ids[count] = id;

        var target = GetArchetype(ids);
        source.SetWithAdded(id, target);
        target.SetWithRemoved(id, source);
        return target;
    }

    private Archetype LinkWithRemoved(Archetype source, int id)
    {
        Span<int> ids = stackalloc int[source.Ids.Length - 1];
        var count = 0;
        foreach (var existing in source.Ids)
        {
            if (existing != id)
                ids[count++] = existing;
        }

        var target = GetArchetype(ids);
        source.SetWithRemoved(id, target);
        target.SetWithAdded(id, source);
        return target;
    }

    private Archetype GetArchetypeSorting(Span<int> ids)
    {
        ThrowIfRepeated(ids);
        return GetArchetype(ids);
    }

    /// <summary>Sorts <paramref name="ids"/> and refuses a component type named twice.</summary>
    internal static void ThrowIfRepeated(Span<int> ids)
    {
        if (SortAndDeduplicate(ids) != ids.Length)
            throw new ArgumentException("An entity cannot have two components of the same type.");
    }

    private Archetype GetArchetype(ReadOnlySpan<int> sortedIds)
    {
        ThrowIfDisposed();

        // FNV-1a over the ids.
        var hash = 14695981039346656037UL;
        foreach (var id in sortedIds)
            hash = (hash ^ (uint)id) * 1099511628211UL;

        _archetypesByHash.TryGetValue(hash, out var first);
        for (var archetype = first; archetype is not null; archetype = archetype.NextInBucket)
        {
            if (sortedIds.SequenceEqual(archetype.Ids))
                return archetype;
        }

        var created = new Archetype(this, sortedIds, hash) { NextInBucket = first };
        _archetypesByHash[hash] = created;
        _archetypes.Add(created);
        return created;
    }
}
