using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// One chunk of a <see cref="Query"/>'s entities: up to 16 KB of rows that all have the same components. Systems read
/// the rows as columns, one span per component, with row <c>i</c> of every span belonging to entity <c>Entities[i]</c>.
/// Valid until the world's next structural change (spawn, despawn, add, remove).
/// </summary>
public readonly unsafe struct ChunkView
{
    private readonly Chunk _chunk;

    internal ChunkView(Chunk chunk) => _chunk = chunk;

    /// <summary>Entities in the chunk, at least 1.</summary>
    public int Count => _chunk.Count;

    /// <summary>The entities, in row order.</summary>
    public ReadOnlySpan<Entity> Entities => new(_chunk.Entities, _chunk.Count);

    /// <summary>True when the chunk's entities have component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public bool Has<T>()
        where T : unmanaged => _chunk.Archetype.Has(ComponentType<T>.Id);

    /// <summary>
    /// The column of <typeparamref name="T"/> for writing. Throws when the chunk has no such component (the query did
    /// not ask for it) or when it is a tag.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> Column<T>()
        where T : unmanaged
    {
        var column = _chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0 || ComponentType<T>.IsTag)
            ThrowNoColumn(typeof(T), column >= 0);
        return new Span<T>(_chunk.Data + _chunk.Archetype.Offsets[column], _chunk.Count);
    }

    /// <summary>The column of <typeparamref name="T"/> for reading. Throws as <see cref="Column{T}"/> does.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<T> ReadColumn<T>()
        where T : unmanaged => Column<T>();

    /// <summary>The column of an optional component; false when this chunk's entities do not have it.</summary>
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

        column = new Span<T>(_chunk.Data + _chunk.Archetype.Offsets[index], _chunk.Count);
        return true;
    }

    private void ThrowNoColumn(Type type, bool isTag) =>
        throw new InvalidOperationException(isTag
            ? $"{type.Name} is a tag and has no column. Filter on it in the query instead."
            : $"This chunk's entities have no {type.Name} (they have: {_chunk.Archetype.Describe()}). Add With<{type.Name}>() to the query.");
}
