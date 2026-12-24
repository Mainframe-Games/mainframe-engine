namespace MainframeEngine.Ecs;

/// <summary>
/// The entities of a <see cref="World"/> that have every component of one set and none of another, as chunks
/// (docs/engine/ecs.md#queries). A world keeps one query per filter: build it once, keep it in a field, and iterate it
/// every frame, which allocates nothing. It follows archetypes created later.
/// </summary>
/// <example><code>
/// foreach (var chunk in world.Query&lt;Position, Velocity&gt;())
/// {
///     var positions = chunk.Column&lt;Position&gt;();
///     var velocities = chunk.ReadColumn&lt;Velocity&gt;();
///     for (var i = 0; i &lt; chunk.Count; i++)
///         positions[i].Value += velocities[i].Value * delta;
/// }
/// </code></example>
public sealed class Query
{
    private readonly World _world;
    private int[] _with;
    private int[] _without;
    private readonly List<Archetype> _matches = [];
    private int _archetypesSeen;

    internal Query(World world, ReadOnlySpan<int> with, ReadOnlySpan<int> without)
    {
        _world = world;
        _with = with.ToArray();
        _without = without.ToArray();
    }

    /// <summary>Entities that match now.</summary>
    public int EntityCount
    {
        get
        {
            Refresh();
            var count = 0;
            foreach (var archetype in _matches)
                count += archetype.EntityCount;
            return count;
        }
    }

    /// <summary>Chunks that <c>foreach</c> visits now.</summary>
    public int ChunkCount
    {
        get
        {
            Refresh();
            var count = 0;
            foreach (var archetype in _matches)
                count += archetype.ChunkCount;
            return count;
        }
    }

    /// <summary>True when no entity matches.</summary>
    public bool IsEmpty => EntityCount == 0;

    /// <summary>
    /// Visits every chunk with at least one entity. Until the loop ends, the world refuses structural changes (spawn,
    /// despawn, add, remove), because they would move rows under the spans; a <c>foreach</c> releases that on any exit.
    /// </summary>
    public ChunkEnumerator GetEnumerator()
    {
        Refresh();
        return new ChunkEnumerator(_world, _matches);
    }

    /// <summary>The archetypes that match now.</summary>
    internal List<Archetype> Archetypes
    {
        get
        {
            Refresh();
            return _matches;
        }
    }

    internal bool HasFilter(ReadOnlySpan<int> with, ReadOnlySpan<int> without) =>
        with.SequenceEqual(_with) && without.SequenceEqual(_without);

    /// <summary>Asks for the next version of the components in <paramref name="swaps"/>, as <see cref="World.Swap"/> puts them in place. One that is gone is not asked for.</summary>
    internal void Swap(IReadOnlyDictionary<int, ComponentSwap> swaps)
    {
        (_with, _without) = (World.SwappedIds(_with, swaps), World.SwappedIds(_without, swaps));
        _matches.Clear();
        _archetypesSeen = 0;
    }

    private void Refresh()
    {
        _world.ThrowIfDisposed();
        var archetypes = _world.Archetypes;
        for (; _archetypesSeen < archetypes.Count; _archetypesSeen++)
        {
            var archetype = archetypes[_archetypesSeen];
            if (Matches(archetype))
                _matches.Add(archetype);
        }
    }

    private bool Matches(Archetype archetype)
    {
        foreach (var id in _with)
        {
            if (!archetype.Has(id))
                return false;
        }

        foreach (var id in _without)
        {
            if (archetype.Has(id))
                return false;
        }

        return true;
    }

    /// <summary>The chunks of a <see cref="Query"/>, for <c>foreach</c>.</summary>
    public ref struct ChunkEnumerator
    {
        private readonly World _world;
        private readonly List<Archetype> _archetypes;
        private int _archetype;
        private int _chunk;
        private bool _released;

        internal ChunkEnumerator(World world, List<Archetype> archetypes)
        {
            _world = world;
            _archetypes = archetypes;
            _chunk = -1;
            world.BeginIteration();
        }

        /// <summary>The chunk the loop is on.</summary>
        public readonly ChunkView Current => new(_archetypes[_archetype].Chunks[_chunk], _world.ChangeTick);

        /// <summary>Moves to the next chunk; false after the last.</summary>
        public bool MoveNext()
        {
            while (_archetype < _archetypes.Count)
            {
                if (++_chunk < _archetypes[_archetype].ChunkCount)
                    return true;
                _archetype++;
                _chunk = -1;
            }

            return false;
        }

        /// <summary>Lets the world make structural changes again.</summary>
        public void Dispose()
        {
            if (_released)
                return;
            _released = true;
            _world.EndIteration();
        }
    }
}

/// <summary>
/// Builds a <see cref="Query"/> with tags and exclusions: <c>world.QueryBuilder().With&lt;Position&gt;().Without&lt;Static&gt;().Build()</c>.
/// Build once and keep the query; the builder itself allocates.
/// </summary>
public sealed class QueryBuilder
{
    private readonly World _world;
    private readonly List<int> _with = [];
    private readonly List<int> _without = [];

    internal QueryBuilder(World world) => _world = world;

    /// <summary>Entities must have component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public QueryBuilder With<T>()
        where T : unmanaged
    {
        if (!_with.Contains(ComponentType<T>.Id))
            _with.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>Entities must not have component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public QueryBuilder Without<T>()
        where T : unmanaged
    {
        if (!_without.Contains(ComponentType<T>.Id))
            _without.Add(ComponentType<T>.Id);
        return this;
    }

    internal void With(int id)
    {
        if (!_with.Contains(id))
            _with.Add(id);
    }

    internal void Without(int id)
    {
        if (!_without.Contains(id))
            _without.Add(id);
    }

    /// <summary>The world's query for this filter (the same object for the same filter).</summary>
    public Query Build()
    {
        foreach (var id in _with)
        {
            if (_without.Contains(id))
            {
                throw new InvalidOperationException(
                    $"The query asks for entities both with and without {ComponentRegistry.Info(id).Type.Name}, which matches nothing.");
            }
        }

        _with.Sort();
        _without.Sort();
        return _world.GetQuery(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_with), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_without));
    }
}
