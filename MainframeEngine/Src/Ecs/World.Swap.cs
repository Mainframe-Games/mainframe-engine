namespace MainframeEngine.Ecs;

/// <summary>Makes a component of the next version of its type.</summary>
/// <param name="from">The component as it was.</param>
/// <param name="to">The new one.</param>
internal delegate void ComponentConversion(ReadOnlySpan<byte> from, Span<byte> to);

/// <summary>What becomes of the components of one type when the code that declares it is replaced.</summary>
/// <param name="To">The id of the type's next version; -1 when it has none, and entities lose the component.</param>
/// <param name="Convert">Makes one of the other. Not called for a tag.</param>
/// <param name="EntityOffsets">Where the entity fields of the old version went, by their offset; those that are gone are not in it.</param>
internal sealed record ComponentSwap(int To, ComponentConversion Convert, IReadOnlyDictionary<int, int> EntityOffsets);

/// <content>Components whose type is replaced by its next version, for code reload (docs/tools/code-reload.md).</content>
public sealed unsafe partial class World
{
    /// <summary>
    /// Gives every entity the next version of the components in <paramref name="swaps"/>, by the id of the old one. Entities stay who they are, and queries visit them in the same
    /// order as before.
    /// </summary>
    /// <returns>How many entities it was.</returns>
    internal int Swap(IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        ThrowIfIterating();
        var count = 0;
        if (_disposed)
            return count;
        var order = new List<Archetype>();
        var retired = new List<Archetype>();
        foreach (var source in _archetypes.ToArray())
        {
            if (source.EntityCount == 0 || !Array.Exists(source.Ids, swaps.ContainsKey))
            {
                order.Add(source);
                continue;
            }

            count += source.EntityCount;
            var ids = SwappedIds(source.Ids, swaps);
            var target = GetArchetype(ids);
            if (source.IsGroup)
                target = GroupOf(target, source.Group);
            Move(source, target, swaps);
            order.Add(target);
            retired.Add(source);
        }

        Archetype[] all = [.. order.Concat(retired).Concat(_archetypes).Distinct()]; // and those that only groups are parts of
        _archetypes.Clear();
        _archetypes.AddRange(all);
        foreach (var query in _queries)
            query.Swap(swaps);
        if (count > 0)
            AdvanceChangeTick();
        return count;
    }

    /// <summary>The ids of a set of components after the swap, ascending.</summary>
    internal static int[] SwappedIds(int[] ids, IReadOnlyDictionary<int, ComponentSwap> swaps) =>
        [.. ids.Select(id => swaps.TryGetValue(id, out var swap) ? swap.To : id).Where(static id => id >= 0).Order()];

    private void Move(Archetype source, Archetype target, IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        var conversions = new List<(int From, int To, ComponentSwap Swap)>();
        for (var column = 0; column < source.Ids.Length; column++)
        {
            if (swaps.TryGetValue(source.Ids[column], out var swap) && swap.To >= 0 && target.ColumnOf(swap.To) is var to && target.Sizes[to] > 0)
                conversions.Add((column, to, swap));
        }

        if (CanKeepChunks(source, target))
            RewriteChunks(source, target, swaps);
        else
            MoveRows(source, target, conversions);
        _structuralChanges += source.EntityCount;
        source.EntityCount = 0;
        if (source.IsGroup)
            RetireGroup(source);
    }

    // As many rows to a chunk as before.
    private static bool CanKeepChunks(Archetype source, Archetype target)
    {
        if (target.ChunkCount > 0)
            return false;
        for (var i = 0; i < source.ChunkCount; i++)
        {
            var capacity = LayoutOf(target, source.Chunks[i]).Capacity;
            if (i < source.ChunkCount - 1 ? source.Chunks[i].Count != capacity : source.Chunks[i].Count > capacity)
                return false;
        }

        return true;
    }

    private static ChunkLayout LayoutOf(Archetype archetype, Chunk chunk) => chunk.IsLarge ? archetype.Large : archetype.Small;

    // The chunks stay what they are, with the change ticks of their columns, so that nobody takes the entities for changed. That would be more than work for nothing: the physics solver, for one,
    // starts over with a body that was moved.
    private void RewriteChunks(Archetype source, Archetype target, IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        var count = source.ChunkCount;
        for (var i = 0; i < count; i++)
        {
            var chunk = source.Chunks[i];
            source.Chunks[i] = null!;
            var old = new ReadOnlySpan<byte>(chunk.Data, chunk.IsLarge ? Chunk.LargeBytes : Chunk.SmallBytes).ToArray();
            var (oldOffsets, oldTicks, layout) = (chunk.Offsets, chunk.Ticks, LayoutOf(target, chunk));
            chunk.Archetype = target;
            chunk.Offsets = layout.Offsets;
            chunk.Capacity = layout.Capacity;
            chunk.Ticks = new ulong[Math.Max(8, target.Ids.Length)];
            chunk.Ticks.AsSpan().Fill(chunk.RowsTick);
            chunk.RowsTick = _changeTick; // whoever has pointers into the chunk looks at this
            for (var from = 0; from < source.Ids.Length; from++)
            {
                var swap = swaps.GetValueOrDefault(source.Ids[from]);
                if ((swap?.To ?? source.Ids[from]) is var id && id < 0)
                    continue;
                var to = target.ColumnOf(id);
                chunk.Ticks[to] = oldTicks[from];
                var (size, targetSize) = (source.Sizes[from], target.Sizes[to]);
                var column = new Span<byte>(chunk.Data + chunk.Offsets[to], chunk.Count * targetSize);
                if (swap is null)
                {
                    old.AsSpan(oldOffsets[from], chunk.Count * size).CopyTo(column);
                    continue;
                }

                for (var row = 0; row < chunk.Count && targetSize > 0; row++)
                    swap.Convert(old.AsSpan(oldOffsets[from] + (row * size), size), column.Slice(row * targetSize, targetSize));
            }

            if (target.ChunkCount == target.Chunks.Length)
                Array.Resize(ref target.Chunks, target.Chunks.Length * 2);
            target.Chunks[target.ChunkCount++] = chunk;
            target.EntityCount += chunk.Count;
        }

        source.ChunkCount = 0;
        _structureVersion++;
    }

    private void MoveRows(Archetype source, Archetype target, List<(int From, int To, ComponentSwap Swap)> conversions)
    {
        var copies = new RowCopies(source, target);
        for (var i = 0; i < source.ChunkCount; i++)
        {
            var chunk = source.Chunks[i];
            for (var row = 0; row < chunk.Count; row++)
            {
                var entity = chunk.Entities[row];
                var targetChunk = AddRow(target, out var targetRow);
                targetChunk.Entities[targetRow] = entity;
                CopyRow(copies.Between(chunk, targetChunk), chunk, row, targetChunk, targetRow);
                foreach (var (from, to, swap) in conversions)
                {
                    var (size, targetSize) = (source.Sizes[from], target.Sizes[to]);
                    swap.Convert(
                        new ReadOnlySpan<byte>(chunk.Data + chunk.Offsets[from] + (row * size), size),
                        new Span<byte>(targetChunk.Data + targetChunk.Offsets[to] + (targetRow * targetSize), targetSize));
                }

                ref var record = ref _records[entity.Index];
                (record.Chunk, record.Row) = (targetChunk, targetRow);
            }

            chunk.Count = 0;
        }

        while (source.ChunkCount > 0)
            ReturnLastChunk(source);
    }
}
