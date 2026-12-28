using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// One chunk of a <see cref="Query"/>'s entities: up to 128 KB of rows that all have the same components. Systems read
/// the rows as columns, one span per component, with row <c>i</c> of every span belonging to entity <c>Entities[i]</c>.
/// A system that runs on several threads can get a chunk in pieces, each a view of some of its rows.
/// Valid until the world's next structural change (spawn, despawn, add, remove).
/// </summary>
public readonly unsafe struct ChunkView
{
    private readonly Chunk _chunk;
    private readonly ulong _tick; // what writes through this view stamp
    private readonly int _start;
    private readonly int _count;

    internal ChunkView(Chunk chunk, ulong tick)
        : this(chunk, tick, 0, chunk.Count)
    {
    }

    private ChunkView(Chunk chunk, ulong tick, int start, int count)
    {
        _chunk = chunk;
        _tick = tick;
        _start = start;
        _count = count;
    }

    /// <summary>Entities in the view, at least 1.</summary>
    public int Count => _count;

    /// <summary>
    /// The rows a job takes from this chunk at a time: a large chunk's are about as many as a small one holds, and a
    /// multiple of a cache line's worth, so that two jobs share at most one line per column.
    /// </summary>
    internal int SliceRows => _chunk.IsLarge ? Math.Max(_chunk.Capacity / Archetype.SmallChunks, 1) + 63 & ~63 : _chunk.Capacity;

    internal Chunk Chunk => _chunk;

    internal ChunkView At(ulong tick) => new(_chunk, tick, _start, _count);

    internal ChunkView Slice(int start, int count) => new(_chunk, _tick, _start + start, count);

    /// <summary>Grows the view by <paramref name="next"/> when that starts where this one ends.</summary>
    internal bool TryJoin(in ChunkView next, out ChunkView joined)
    {
        var follows = ReferenceEquals(_chunk, next._chunk) && next._start == _start + _count;
        joined = follows ? new ChunkView(_chunk, _tick, _start, _count + next._count) : this;
        return follows;
    }

    /// <summary>The entities, in row order.</summary>
    public ReadOnlySpan<Entity> Entities => new(_chunk.Entities + _start, _count);

    /// <summary>True when the chunk's entities have component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public bool Has<T>()
        where T : unmanaged => _chunk.Archetype.Has(ComponentType<T>.Id);

    /// <summary>
    /// The column of <typeparamref name="T"/> for writing; marks it changed at the world's change tick (a system's
    /// own tick inside a system). Throws
    /// when the chunk has no such component (the query did not ask for it) or when it is a tag.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> Column<T>()
        where T : unmanaged
    {
        var column = _chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0 || ComponentType<T>.IsTag)
            ThrowNoColumn(typeof(T), column >= 0);
        _chunk.Ticks[column] = _tick;
        return new Span<T>((T*)(_chunk.Data + _chunk.Offsets[column]) + _start, _count);
    }

    /// <summary>
    /// The column of <typeparamref name="T"/> for reading; does not mark it changed. Throws as <see cref="Column{T}"/> does.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<T> ReadColumn<T>()
        where T : unmanaged
    {
        var column = _chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0 || ComponentType<T>.IsTag)
            ThrowNoColumn(typeof(T), column >= 0);
        return new ReadOnlySpan<T>((T*)(_chunk.Data + _chunk.Offsets[column]) + _start, _count);
    }

    /// <summary>
    /// The world's change tick when <typeparamref name="T"/>'s column in this chunk was last written, or had rows added
    /// or moved in. A tag's tick moves only with its rows. Throws when the chunk has no <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public ulong ChangeTick<T>()
        where T : unmanaged
    {
        var column = _chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0)
            ThrowNoColumn(typeof(T), false);
        return _chunk.Ticks[column];
    }

    /// <summary>
    /// True when <typeparamref name="T"/>'s column changed after tick <paramref name="since"/>: a system passes the
    /// world's <see cref="World.ChangeTick"/> from its previous run and skips the chunks that return false.
    /// </summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    /// <param name="since">A tick read from <see cref="World.ChangeTick"/> earlier; 0 sees everything.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasChanged<T>(ulong since)
        where T : unmanaged => World.IsNewer(ChangeTick<T>(), since);

    /// <summary>The column of an optional component, for writing (marks it changed); false when this chunk's entities do not have it.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="column">The column, or an empty span.</param>
    public bool TryGetColumn<T>(out Span<T> column)
        where T : unmanaged
    {
        var index = _chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (index < 0 || ComponentType<T>.IsTag)
        {
            column = default;
            return false;
        }

        _chunk.Ticks[index] = _tick;
        column = new Span<T>((T*)(_chunk.Data + _chunk.Offsets[index]) + _start, _count);
        return true;
    }

    private void ThrowNoColumn(Type type, bool isTag) =>
        throw new InvalidOperationException(isTag
            ? $"{type.Name} is a tag and has no column. Filter on it in the query instead."
            : $"This chunk's entities have no {type.Name} (they have: {_chunk.Archetype.Describe()}). Add With<{type.Name}>() to the query.");
}
