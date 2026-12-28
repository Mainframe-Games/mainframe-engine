using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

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
        var entity = Create(SpawnArchetype<T1>([ComponentType<T1>.Id]), out var chunk, out var row);
        SetNew(chunk, row, c1);
        return entity;
    }

    /// <summary>Creates an entity with two components of different types.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    public Entity Spawn<T1, T2>(in T1 c1, in T2 c2)
        where T1 : unmanaged
        where T2 : unmanaged
    {
        var entity = Create(SpawnArchetype<(T1, T2)>([ComponentType<T1>.Id, ComponentType<T2>.Id]), out var chunk, out var row);
        SetNew(chunk, row, c1);
        SetNew(chunk, row, c2);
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
        var archetype = SpawnArchetype<(T1, T2, T3)>([ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id]);
        var entity = Create(archetype, out var chunk, out var row);
        SetNew(chunk, row, c1);
        SetNew(chunk, row, c2);
        SetNew(chunk, row, c3);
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
        var archetype = SpawnArchetype<(T1, T2, T3, T4)>(
            [ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id, ComponentType<T4>.Id]);
        var entity = Create(archetype, out var chunk, out var row);
        SetNew(chunk, row, c1);
        SetNew(chunk, row, c2);
        SetNew(chunk, row, c3);
        SetNew(chunk, row, c4);
        return entity;
    }

    /// <summary>Creates an entity with five components of different types.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    /// <typeparam name="T4">Another one.</typeparam>
    /// <typeparam name="T5">Another one.</typeparam>
    public Entity Spawn<T1, T2, T3, T4, T5>(in T1 c1, in T2 c2, in T3 c3, in T4 c4, in T5 c5)
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
        where T4 : unmanaged
        where T5 : unmanaged
    {
        var archetype = SpawnArchetype<(T1, T2, T3, T4, T5)>(
            [ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id, ComponentType<T4>.Id, ComponentType<T5>.Id]);
        var entity = Create(archetype, out var chunk, out var row);
        SetNew(chunk, row, c1);
        SetNew(chunk, row, c2);
        SetNew(chunk, row, c3);
        SetNew(chunk, row, c4);
        SetNew(chunk, row, c5);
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
        _structuralChanges++;
    }

    /// <summary>Removes every entity a query matches, a chunk at a time: much faster than one by one. Not while a query is being iterated.</summary>
    public void Despawn(Query query)
    {
        ThrowIfIterating();
        foreach (var archetype in query.Archetypes)
        {
            if (archetype.World != this)
                throw new ArgumentException("The query is of another world.", nameof(query));
            for (var i = archetype.ChunkCount - 1; i >= 0; i--)
            {
                var chunk = archetype.Chunks[i];
                for (var row = chunk.Count - 1; row >= 0; row--)
                    FreeIndex(chunk.Entities[row].Index);
                chunk.Count = 0;
                ReturnLastChunk(archetype);
            }

            _entityCount -= archetype.EntityCount;
            _structuralChanges += archetype.EntityCount;
            if (archetype.IsGroup && archetype.EntityCount > 0)
                RetireGroup(archetype);
            archetype.EntityCount = 0;
        }

        _structureVersion++;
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
        var edge = source.GetWithAdded(id); // there is one only when the archetype does not have the component
        if (edge is not null || !source.Has(id))
        {
            ThrowIfIterating();
            Move(ref record, edge ?? LinkWithAdded(source, id));
            SetNew(record.Chunk!, record.Row, value);
            return;
        }

        Write(record.Chunk!, record.Row, value);
    }

    /// <summary>Takes the entity's <typeparamref name="T"/> away, moving it to the archetype without it; false when it had none.</summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public bool Remove<T>(Entity entity)
        where T : unmanaged => Remove(entity, ComponentType<T>.Id);

    /// <summary>As <see cref="Remove{T}"/>, for the id of a component type.</summary>
    internal bool Remove(Entity entity, int id)
    {
        ref var record = ref Record(entity);
        var source = record.Chunk!.Archetype;
        var edge = source.GetWithRemoved(id); // there is one only when the archetype has the component
        if (edge is null && !source.Has(id))
            return false;

        ThrowIfIterating();
        Move(ref record, edge ?? LinkWithRemoved(source, id));
        return true;
    }

    /// <summary>As <see cref="Add{T}"/>, for the id of a component type and the bytes of its value.</summary>
    internal void Add(Entity entity, int id, ReadOnlySpan<byte> value)
    {
        ref var record = ref Record(entity);
        var source = record.Chunk!.Archetype;
        if (!source.Has(id))
        {
            ThrowIfIterating();
            Move(ref record, source.GetWithAdded(id) ?? LinkWithAdded(source, id));
        }

        var chunk = record.Chunk!;
        if (chunk.Archetype.ColumnOf(id) is not (>= 0 and var column) || value.IsEmpty)
            return; // a tag
        var size = chunk.Archetype.Sizes[column];
        if (value.Length != size)
            throw new ArgumentException($"{ComponentRegistry.Info(id).Type.Name} has {size} bytes, not {value.Length}.", nameof(value));
        chunk.Ticks[column] = _changeTick;
        value.CopyTo(new Span<byte>(chunk.Data + chunk.Offsets[column] + (record.Row * size), size));
    }

    /// <summary>
    /// Moves the entity to the chunks of <paramref name="group"/>, or out of any group for null. A chunk holds entities of one group, so
    /// that what they share (the render world's: a piece of the world) can be tested once per chunk. An entity in a group cannot
    /// gain or lose components.
    /// </summary>
    internal void SetGroup(Entity entity, long? group)
    {
        ref var record = ref Record(entity);
        var source = record.Chunk!.Archetype;
        if (source.IsGroup ? source.Group == group : group is null)
            return;
        ThrowIfIterating();
        var target = group is { } key ? GroupOf(source.Ungrouped, key) : source.Ungrouped;
        var sourceChunk = record.Chunk;
        var sourceRow = record.Row;
        _structuralChanges++;
        var targetChunk = AddRow(target, out var targetRow);
        targetChunk.Entities[targetRow] = sourceChunk.Entities[sourceRow];
        CopyRow(source.RowCopies.Between(sourceChunk, targetChunk), sourceChunk, sourceRow, targetChunk, targetRow);
        RemoveRow(sourceChunk, sourceRow);
        record.Chunk = targetChunk;
        record.Row = targetRow;
        if (target.IsGroup)
            KeepSpareGroup(target.Ungrouped);
    }

    // An entity enters its new group before it leaves the old one. With a spare, one that travels from group to group in the middle of
    // a game allocates nothing.
    private void KeepSpareGroup(Archetype ungrouped)
    {
        if (ungrouped.EmptyGroups!.Count == 0)
        {
            var spare = new Archetype(ungrouped);
            _archetypes.Add(spare); // queries find it like any other, and keep it while it is empty
            ungrouped.EmptyGroups.Push(spare);
        }

        if (_smallPool.Count == 0)
            _smallPool.Push(new Chunk(_freeChunkIds.TryPop(out var id) ? id : _chunkIdCount++, false) { Ticks = new ulong[Math.Max(8, ungrouped.Ids.Length)] });
    }

    /// <summary>The group the entity is in, or null.</summary>
    internal long? GroupOf(Entity entity) => Record(entity).Chunk!.Archetype is { IsGroup: true } archetype ? archetype.Group : null;

    /// <summary>Adds every entity that shares <paramref name="member"/>'s components and group to <paramref name="entities"/>.</summary>
    internal void CopyGroup(Entity member, List<Entity> entities)
    {
        var archetype = Record(member).Chunk!.Archetype;
        for (var i = 0; i < archetype.ChunkCount; i++)
            entities.AddRange(new ReadOnlySpan<Entity>(archetype.Chunks[i].Entities, archetype.Chunks[i].Count));
    }

    private Archetype GroupOf(Archetype ungrouped, long group)
    {
        var groups = ungrouped.Groups ??= [];
        if (groups.TryGetValue(group, out var archetype))
            return archetype;
        if (!(ungrouped.EmptyGroups ??= new()).TryPop(out archetype))
        {
            archetype = new Archetype(ungrouped);
            _archetypes.Add(archetype); // queries find it like any other, and keep it while it is empty
        }

        archetype.Group = group;
        groups.Add(group, archetype);
        return archetype;
    }

    private static void RetireGroup(Archetype archetype)
    {
        archetype.Ungrouped.Groups!.Remove(archetype.Group);
        archetype.Ungrouped.EmptyGroups!.Push(archetype);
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
        ((T*)(chunk.Data + chunk.Offsets[column]))[row] = value;
    }

    /// <summary>Sets a value in a row just added, whose columns <see cref="AddRow"/> has already marked changed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetNew<T>(Chunk chunk, int row, in T value)
        where T : unmanaged
    {
        if (ComponentType<T>.IsTag)
            return;
        ((T*)(chunk.Data + chunk.Offsets[chunk.Archetype.ColumnOf(ComponentType<T>.Id)]))[row] = value;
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
        _structuralChanges++;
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

    /// <summary>Moves the entity's row along <paramref name="edge"/>, copying the components both archetypes have.</summary>
    private void Move(ref EntityRecord record, ArchetypeEdge edge)
    {
        var sourceChunk = record.Chunk!;
        var sourceRow = record.Row;
        _structuralChanges++;
        var targetChunk = AddRow(edge.Target, out var targetRow);
        targetChunk.Entities[targetRow] = sourceChunk.Entities[sourceRow];
        CopyRow(edge.Copies.Between(sourceChunk, targetChunk), sourceChunk, sourceRow, targetChunk, targetRow);
        RemoveRow(sourceChunk, sourceRow);
        record.Chunk = targetChunk;
        record.Row = targetRow;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyRow(ColumnCopy[] copies, Chunk source, int sourceRow, Chunk target, int targetRow)
    {
        foreach (ref readonly var copy in copies.AsSpan())
        {
            var size = copy.Size;
            var from = source.Data + copy.SourceOffset + (sourceRow * size);
            var to = target.Data + copy.TargetOffset + (targetRow * size);

            // A block copy of a size the JIT cannot see is a call: spare the common small components that.
            switch (size)
            {
                case 4:
                    Unsafe.WriteUnaligned(to, Unsafe.ReadUnaligned<uint>(from));
                    break;
                case 8:
                    Unsafe.WriteUnaligned(to, Unsafe.ReadUnaligned<ulong>(from));
                    break;
                case 12:
                    Unsafe.WriteUnaligned(to, Unsafe.ReadUnaligned<ulong>(from));
                    Unsafe.WriteUnaligned(to + 8, Unsafe.ReadUnaligned<uint>(from + 8));
                    break;
                case 16:
                    Vector128.Store(Vector128.Load(from), to);
                    break;
                default:
                    Unsafe.CopyBlockUnaligned(to, from, (uint)size);
                    break;
            }
        }
    }

    private Chunk AddRow(Archetype archetype, out int row)
    {
        var chunk = archetype.ChunkCount > 0 ? archetype.Chunks[archetype.ChunkCount - 1] : null;
        if (chunk is null || chunk.Count == chunk.Capacity)
            chunk = AddChunk(archetype);

        // A new row is a change to every column of its chunk.
        _structureVersion++;
        chunk.MarkAll(_changeTick);
        row = chunk.Count++;
        archetype.EntityCount++;
        return chunk;
    }

    /// <summary>An empty chunk at the end of the archetype: small for the first few, so that small archetypes waste little.</summary>
    private Chunk AddChunk(Archetype archetype)
    {
        var large = archetype.ChunkCount >= Archetype.SmallChunks;
        if (!(large ? _largePool : _smallPool).TryPop(out var chunk))
            chunk = new Chunk(_freeChunkIds.TryPop(out var id) ? id : _chunkIdCount++, large);
        if (archetype.ChunkCount == archetype.Chunks.Length)
            Array.Resize(ref archetype.Chunks, archetype.Chunks.Length * 2);
        var layout = large ? archetype.Large : archetype.Small;
        chunk.Archetype = archetype;
        chunk.Offsets = layout.Offsets;
        chunk.Capacity = layout.Capacity;
        chunk.IndexInArchetype = archetype.ChunkCount;
        chunk.Count = 0;
        if (chunk.Ticks.Length < archetype.Ids.Length)
            chunk.Ticks = new ulong[archetype.Ids.Length];
        archetype.Chunks[archetype.ChunkCount++] = chunk;
        return chunk;
    }

    /// <summary>
    /// Frees a row by moving the archetype's last row into it (and repointing that entity's record), then returns an
    /// emptied last chunk to the pool.
    /// </summary>
    private void RemoveRow(Chunk chunk, int row)
    {
        _structureVersion++;
        var archetype = chunk.Archetype;
        var last = archetype.Chunks[archetype.ChunkCount - 1];
        var lastRow = last.Count - 1;
        if (chunk != last || row != lastRow)
        {
            var moved = last.Entities[lastRow];
            chunk.Entities[row] = moved;
            CopyRow(archetype.RowCopies.Between(last, chunk), last, lastRow, chunk, row);

            ref var movedRecord = ref _records[moved.Index];
            movedRecord.Chunk = chunk;
            movedRecord.Row = row;
            chunk.MarkAll(_changeTick);
        }

        last.Count--;
        archetype.EntityCount--;
        if (last.Count == 0)
            ReturnLastChunk(archetype);
        if (archetype.EntityCount == 0 && archetype.IsGroup)
            RetireGroup(archetype);
    }

    /// <summary>Puts the archetype's last chunk, which is empty, back into the pool.</summary>
    private void ReturnLastChunk(Archetype archetype)
    {
        var last = archetype.Chunks[--archetype.ChunkCount];
        archetype.Chunks[archetype.ChunkCount] = null!;
        last.Archetype = null!;
        (last.IsLarge ? _largePool : _smallPool).Push(last);
    }

    private ArchetypeEdge LinkWithAdded(Archetype source, int id)
    {
        ThrowIfGrouped(source);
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
        target.SetWithRemoved(id, source);
        return source.SetWithAdded(id, target);
    }

    private static void ThrowIfGrouped(Archetype source)
    {
        if (source.IsGroup)
            throw new InvalidOperationException("An entity in a group cannot gain or lose components: take it out of the group first.");
    }

    private ArchetypeEdge LinkWithRemoved(Archetype source, int id)
    {
        ThrowIfGrouped(source);
        Span<int> ids = stackalloc int[source.Ids.Length - 1];
        var count = 0;
        foreach (var existing in source.Ids)
        {
            if (existing != id)
                ids[count++] = existing;
        }

        var target = GetArchetype(ids);
        target.SetWithAdded(id, source);
        return source.SetWithRemoved(id, target);
    }

    /// <summary>
    /// The archetype a typed <c>Spawn</c> creates in, looked up once per world and list of types;
    /// <typeparamref name="TKey"/> is the tuple of them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Archetype SpawnArchetype<TKey>(Span<int> ids)
        where TKey : unmanaged
    {
        var cache = _spawnArchetypes;
        var key = TypeList<TKey>.Index;
        return (uint)key < (uint)cache.Length && cache[key] is { } archetype ? archetype : FindSpawnArchetype(key, ids);
    }

    private Archetype GetArchetypeSorting(Span<int> ids)
    {
        ThrowIfRepeated(ids);
        return GetArchetype(ids);
    }

    private Archetype FindSpawnArchetype(int key, Span<int> ids)
    {
        var archetype = GetArchetypeSorting(ids);
        if (key >= _spawnArchetypes.Length)
            Array.Resize(ref _spawnArchetypes, Math.Max(key + 1, _spawnArchetypes.Length * 2));
        _spawnArchetypes[key] = archetype;
        return archetype;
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
