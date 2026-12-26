using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// The storage core of the ECS (docs/engine/ecs.md, issue #356): entities as generational handles, their components in
/// archetypes of struct-of-arrays chunks (16 KB, then 128 KB), and queries that hand out the columns as spans. Spawning, despawning,
/// adding and removing components are structural changes: they move rows, so they are refused while a query is being
/// iterated, and they belong to one thread. Reading and writing component values through spans is safe from jobs as
/// long as two jobs do not write the same column of the same chunk. Steady-state use allocates nothing on the managed
/// heap. Chunk memory is native: <see cref="Dispose()"/> the world.
/// </summary>
public sealed unsafe partial class World : IDisposable
{
    private const int MaxComponentsPerEntity = 256;

    private readonly List<Archetype> _archetypes = [];
    private readonly Dictionary<ulong, Archetype> _archetypesByHash = [];
    private readonly List<Query> _queries = [];
    private readonly Stack<Chunk> _smallPool = new();
    private readonly Stack<Chunk> _largePool = new();
    private readonly Archetype _empty;

    // By TypeList<TKey>.Index: what the typed Spawn and Query overloads found before.
    private Archetype?[] _spawnArchetypes = [];
    private Query?[] _typedQueries = [];

    private EntityRecord[] _records = new EntityRecord[256];
    private int _recordCount;
    private int _firstFree = -1;
    private int _entityCount;
    private long _structuralChanges;
    private long _commandsApplied;
    private int _iterations;
    private uint _changeTick = 1;
    private uint _structureVersion;
    private int _chunkIdCount;
    private readonly Stack<int> _freeChunkIds = new();
    private Hierarchy? _hierarchy;
    private TransformPropagation? _transforms;
    private Skeletons? _skeletons;
    private WorldStreaming? _streaming;
    private bool _disposed;

    /// <summary>An empty world.</summary>
    public World() => _empty = GetArchetype([]);

    /// <summary>Frees the chunks of a world that was not disposed.</summary>
    ~World() => FreeChunks();

    /// <summary>Entities alive now.</summary>
    public int EntityCount => _entityCount;

    /// <summary>Entities that were spawned, despawned or moved to another archetype since the world was made, for the profiler.</summary>
    internal long StructuralChanges => _structuralChanges;

    /// <summary>Commands that buffers applied since the world was made, for the profiler.</summary>
    internal long CommandsApplied => _commandsApplied;

    /// <summary>Distinct component sets the world has seen. Archetypes are never removed.</summary>
    public int ArchetypeCount => _archetypes.Count;

    /// <summary>Chunks in use: up to eight of 16 KB per archetype, then 128 KB each.</summary>
    public int ChunkCount
    {
        get
        {
            var count = 0;
            foreach (var archetype in _archetypes)
                count += archetype.ChunkCount;
            return count;
        }
    }

    /// <summary>Empty chunks kept for reuse; <see cref="TrimExcess"/> frees them.</summary>
    public int PooledChunkCount => _smallPool.Count + _largePool.Count;

    /// <summary>
    /// The world's clock for change detection (docs/engine/ecs.md#change-ticks), starting at 1. Every write to a
    /// column stamps it with this value; <see cref="AdvanceChangeTick"/> moves it on.
    /// </summary>
    public uint ChangeTick => _changeTick;

    /// <summary>Which entities hang from which by their <see cref="Parent"/> (docs/engine/transforms.md).</summary>
    public Hierarchy Hierarchy => _hierarchy ??= new Hierarchy(this);

    internal List<Archetype> Archetypes => _archetypes;

    /// <summary>Goes up whenever a row is added, removed or moved: while it stands still, every row is where it was.</summary>
    internal uint StructureVersion => _structureVersion;

    /// <summary>One more than the highest <see cref="Chunk.Id"/>.</summary>
    internal int ChunkIdCount => _chunkIdCount;

    /// <summary>One more than the highest <see cref="Entity.Index"/> used so far.</summary>
    internal int IndexCount => _recordCount;

    /// <summary>The living entity with this <see cref="Entity.Index"/>, or null.</summary>
    internal Entity EntityAt(int index) =>
        (uint)index < (uint)_recordCount && _records[index].Chunk is not null ? new Entity(index, _records[index].Generation) : Entity.Null;

    /// <summary>
    /// The change tick before the last physics step wrote what it moved; 0 without bodies. Chunks whose <see cref="BodyVelocity3D"/> is newer
    /// have some that are between two steps, <see cref="StepFraction"/> of the way.
    /// </summary>
    internal uint BodiesMovedSince { get; set; }

    /// <summary>The same for <see cref="BodyVelocity2D"/>.</summary>
    internal uint Bodies2DMovedSince { get; set; }

    /// <summary>How far the frame is from the step before to the last one, from 0 to 1.</summary>
    internal float StepFraction { get; set; } = 1f;

    /// <summary>
    /// Works out the <see cref="GlobalTransform"/>s from the <see cref="LocalTransform"/>s that changed, parents before
    /// children, on the job workers (docs/engine/transforms.md#propagation). <see cref="Schedules"/> does this at the end of
    /// <see cref="Schedule.PostUpdate"/>; call it yourself in a world without schedules. Refused while a query is iterated.
    /// </summary>
    public void PropagateTransforms() => PropagateTransforms(null);

    internal void PropagateTransforms(JobScheduler? jobs)
    {
        ThrowIfDisposed();
        Skeletons.Finish(jobs); // bones place entities
        (_transforms ??= new TransformPropagation(this, Hierarchy)).Run(jobs);
    }

    /// <summary>The poses of the <see cref="Skeleton"/>s; the first use creates them.</summary>
    internal Skeletons Skeletons => _skeletons ??= new Skeletons(this);

    /// <summary>Its <see cref="Findable"/> entities by place, in 3D and on the canvas.</summary>
    internal NearbyEntities Nearby { get; } = new();

    /// <inheritdoc cref="Nearby"/>
    internal NearbyEntities2D Nearby2D { get; } = new();

    /// <summary>The cells of its <see cref="StreamedWorld"/>s.</summary>
    internal WorldStreaming Streaming => _streaming ??= new WorldStreaming(this);

    /// <summary>The walkers of the <see cref="Walker"/> entities.</summary>
    internal Walkers Walkers => field ??= new Walkers(this);

    /// <summary>Its <see cref="Ragdoll"/>s, once it has bodies.</summary>
    internal EntityRagdolls3D? Ragdolls { get; set; }

    /// <summary>The ground of its <see cref="Terrain"/>s.</summary>
    internal Terrains Terrains => field ??= new Terrains(this);

    /// <summary>The water of its <see cref="River"/>s.</summary>
    internal Rivers Rivers => field ??= new Rivers(this);

    /// <summary>The seas of its <see cref="Ocean"/>s.</summary>
    internal Oceans Oceans => field ??= new Oceans(this);

    /// <summary>The simulated water of its <see cref="Surf"/>s.</summary>
    internal Surfs Surfs => field ??= new Surfs(this);

    internal Floaters Floaters => field ??= new Floaters(this);

    /// <summary>The cards of its <see cref="SprayCards"/>.</summary>
    internal Sprays Sprays => field ??= new Sprays(this);

    /// <summary>What shows its <see cref="TreeInstance"/>s.</summary>
    internal TreeInstances TreeInstances => field ??= new TreeInstances(this);

    /// <summary>What shows its <see cref="Forest"/>s.</summary>
    internal Forests Forests => field ??= new Forests(this);

    /// <summary>The bakes of its <see cref="LightProbeBake"/>s.</summary>
    internal LightProbeBakes LightProbeBakes => field ??= new LightProbeBakes(this);

    /// <summary>Its pages of UI.</summary>
    internal UiPages UiPages => field ??= new UiPages(this);

    /// <summary>The skeletons of its <see cref="SpineFigure"/>s.</summary>
    internal SpineFigures SpineFigures => field ??= new SpineFigures(this);

    /// <summary>The grids of its entities.</summary>
    internal ReferenceGrids ReferenceGrids => field ??= new ReferenceGrids(this);

    /// <summary>The music of its <see cref="MusicPlayer"/>s.</summary>
    internal MusicPlayers MusicPlayers => field ??= new MusicPlayers(this);

    /// <summary>What its labels say.</summary>
    internal LabelTexts LabelTexts { get; } = new();

    /// <summary>The chunk and row a living entity is in.</summary>
    internal Chunk Locate(Entity entity, out int row)
    {
        ref var record = ref Record(entity);
        row = record.Row;
        return record.Chunk!;
    }

    /// <summary>
    /// Moves <see cref="ChangeTick"/> on and returns the new value. Call it after each system: a system that kept the
    /// tick of its previous run then sees, through <see cref="ChunkView.HasChanged{T}"/>, exactly the writes made since.
    /// </summary>
    public uint AdvanceChangeTick()
    {
        // 0 means "before everything" to HasChanged: skip it when the counter wraps.
        if (++_changeTick == 0)
            _changeTick = 1;
        return _changeTick;
    }

    /// <summary>True when <paramref name="tick"/> is after <paramref name="since"/>, also across the counter's wrap; always for 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsNewer(uint tick, uint since) => since == 0 || (int)(tick - since) > 0;

    /// <summary>True when <paramref name="entity"/> was spawned by this world and has not been despawned.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsAlive(Entity entity)
    {
        var records = _records;
        return (uint)entity.Index < (uint)_recordCount
            && records[entity.Index].Generation == entity.Generation
            && records[entity.Index].Chunk is not null;
    }

    /// <summary>True when the living <paramref name="entity"/> has component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public bool Has<T>(Entity entity)
        where T : unmanaged => Has(entity, ComponentType<T>.Id);

    /// <summary>As <see cref="Has{T}"/>, for the id of a component type.</summary>
    internal bool Has(Entity entity, int component) => Record(entity).Chunk!.Archetype.Has(component);

    /// <summary>The bytes of an entity's component, for a tool that knows its type only at run time; empty for a tag and for one it does not have. Valid until the next structural change.</summary>
    internal ReadOnlySpan<byte> Bytes(Entity entity, int component)
    {
        ref var record = ref Record(entity);
        var chunk = record.Chunk!;
        var column = chunk.Archetype.ColumnOf(component);
        if (column < 0)
            return default;
        var size = chunk.Archetype.Sizes[column];
        return new ReadOnlySpan<byte>(chunk.Data + chunk.Offsets[column] + (record.Row * size), size);
    }

    /// <summary>
    /// The entity's <typeparamref name="T"/>, for reading and writing in place; marks its column changed. The reference
    /// is valid until the next structural change. Throws when the entity is not alive or has no <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The component type; not a tag.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Get<T>(Entity entity)
        where T : unmanaged
    {
        ref var record = ref Record(entity);
        var chunk = record.Chunk!;
        var column = chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0 || ComponentType<T>.IsTag)
            ThrowNoComponent(entity, typeof(T), column >= 0);
        chunk.Ticks[column] = _changeTick;
        return ref ((T*)(chunk.Data + chunk.Offsets[column]))[record.Row];
    }

    /// <summary>
    /// The entity's <typeparamref name="T"/> for reading; does not mark it changed. Throws as <see cref="Get{T}"/> does.
    /// </summary>
    /// <typeparam name="T">The component type; not a tag.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly T Read<T>(Entity entity)
        where T : unmanaged
    {
        ref var record = ref Record(entity);
        var chunk = record.Chunk!;
        var column = chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        if (column < 0 || ComponentType<T>.IsTag)
            ThrowNoComponent(entity, typeof(T), column >= 0);
        return ref ((T*)(chunk.Data + chunk.Offsets[column]))[record.Row];
    }

    /// <summary>Copies the entity's <typeparamref name="T"/> out; false when it is not alive or has none.</summary>
    /// <typeparam name="T">The component type; not a tag.</typeparam>
    /// <param name="entity">Any handle, alive or not.</param>
    /// <param name="value">The value, or <c>default</c>.</param>
    public bool TryGet<T>(Entity entity, out T value)
        where T : unmanaged
    {
        if (IsAlive(entity) && !ComponentType<T>.IsTag)
        {
            ref var record = ref _records[entity.Index];
            var chunk = record.Chunk!;
            var column = chunk.Archetype.ColumnOf(ComponentType<T>.Id);
            if (column >= 0)
            {
                value = ((T*)(chunk.Data + chunk.Offsets[column]))[record.Row];
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>Overwrites a component the entity already has. Not a structural change.</summary>
    /// <typeparam name="T">The component type; not a tag.</typeparam>
    public void Set<T>(Entity entity, in T value)
        where T : unmanaged => Get<T>(entity) = value;

    /// <summary>The world's query for entities with <typeparamref name="T1"/>. Allocates only the first time.</summary>
    /// <typeparam name="T1">A component or tag the entities have.</typeparam>
    public Query Query<T1>()
        where T1 : unmanaged => TypedQuery<T1>([ComponentType<T1>.Id]);

    /// <summary>The world's query for entities with both components. Allocates only the first time.</summary>
    /// <typeparam name="T1">A component or tag the entities have.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    public Query Query<T1, T2>()
        where T1 : unmanaged
        where T2 : unmanaged => TypedQuery<(T1, T2)>([ComponentType<T1>.Id, ComponentType<T2>.Id]);

    /// <summary>The world's query for entities with all three components. Allocates only the first time.</summary>
    /// <typeparam name="T1">A component or tag the entities have.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    public Query Query<T1, T2, T3>()
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged =>
        TypedQuery<(T1, T2, T3)>([ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id]);

    /// <summary>The world's query for entities with all four components. Allocates only the first time.</summary>
    /// <typeparam name="T1">A component or tag the entities have.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    /// <typeparam name="T4">Another one.</typeparam>
    public Query Query<T1, T2, T3, T4>()
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
        where T4 : unmanaged =>
        TypedQuery<(T1, T2, T3, T4)>(
            [ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id, ComponentType<T4>.Id]);

    /// <summary>Starts a query with exclusions or more than four components.</summary>
    public QueryBuilder QueryBuilder()
    {
        ThrowIfDisposed();
        return new QueryBuilder(this);
    }

    /// <summary>Frees the empty chunks kept for reuse (after unloading a level, say).</summary>
    public void TrimExcess()
    {
        Free(_smallPool);
        Free(_largePool);

        void Free(Stack<Chunk> pool)
        {
            while (pool.TryPop(out var chunk))
            {
                _freeChunkIds.Push(chunk.Id);
                Chunk.FreeMemory(chunk.Data);
                chunk.Data = null;
            }
        }
    }

    /// <summary>Frees every chunk. The world and its queries throw <see cref="ObjectDisposedException"/> afterwards.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        if (_iterations > 0)
            throw new InvalidOperationException("The world cannot be disposed while a query is being iterated.");
        _disposed = true;
        _spawnArchetypes = []; // so that the typed overloads take the path that checks for disposal
        _typedQueries = [];
        FreeChunks();
        _entityCount = 0;
        _recordCount = 0;
        GC.SuppressFinalize(this);
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>A query is iterated, or systems run.</summary>
    internal bool IsIterating => _iterations > 0;

    internal void BeginIteration() => _iterations++;

    internal void EndIteration() => _iterations--;

    internal Query GetQuery(ReadOnlySpan<int> sortedWith, ReadOnlySpan<int> sortedWithout)
    {
        ThrowIfDisposed();
        foreach (var query in _queries)
        {
            if (query.HasFilter(sortedWith, sortedWithout))
                return query;
        }

        var created = new Query(this, sortedWith, sortedWithout);
        _queries.Add(created);
        return created;
    }

    /// <summary>
    /// The query of a typed <c>Query</c> call, looked up once per world and list of types;
    /// <typeparamref name="TKey"/> is the tuple of them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Query TypedQuery<TKey>(Span<int> with)
        where TKey : unmanaged
    {
        var cache = _typedQueries;
        var key = TypeList<TKey>.Index;
        return (uint)key < (uint)cache.Length && cache[key] is { } query ? query : FindTypedQuery(key, with);
    }

    private Query FindTypedQuery(int key, Span<int> with)
    {
        var count = SortAndDeduplicate(with);
        var query = GetQuery(with[..count], []);
        if (key >= _typedQueries.Length)
            Array.Resize(ref _typedQueries, Math.Max(key + 1, _typedQueries.Length * 2));
        _typedQueries[key] = query;
        return query;
    }

    /// <summary>Sorts ascending in place and drops repeats; returns the count kept.</summary>
    private static int SortAndDeduplicate(Span<int> ids)
    {
        if (ids.Length == 0)
            return 0;

        // An insertion sort, because the lists are short and Span.Sort allocates its comparer on every call under NativeAOT.
        for (var i = 1; i < ids.Length; i++)
        {
            var id = ids[i];
            var at = i;
            for (; at > 0 && ids[at - 1] > id; at--)
                ids[at] = ids[at - 1];
            ids[at] = id;
        }

        var kept = 1;
        for (var i = 1; i < ids.Length; i++)
        {
            if (ids[i] != ids[kept - 1])
                ids[kept++] = ids[i];
        }

        return kept;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref EntityRecord Record(Entity entity)
    {
        if (!IsAlive(entity))
            ThrowNotAlive(entity);
        return ref _records[entity.Index];
    }

    private void ThrowNotAlive(Entity entity)
    {
        ThrowIfDisposed();
        throw new InvalidOperationException(entity.IsNull
            ? "Entity.Null is not an entity."
            : $"Entity {entity} is not alive in this world: it was despawned, or belongs to another world.");
    }

    private void ThrowNoComponent(Entity entity, Type type, bool isTag) =>
        throw new InvalidOperationException(isTag
            ? $"{type.Name} is a tag and has no value. Use Has<{type.Name}>()."
            : $"Entity {entity} has no {type.Name} (it has: {_records[entity.Index].Chunk!.Archetype.Describe()}).");

    private void FreeChunks()
    {
        foreach (var archetype in _archetypes)
        {
            for (var i = 0; i < archetype.ChunkCount; i++)
            {
                Chunk.FreeMemory(archetype.Chunks[i].Data);
                archetype.Chunks[i].Data = null;
            }

            archetype.ChunkCount = 0;
            archetype.EntityCount = 0;
        }

        TrimExcess();
    }

    private static class TypeListCount
    {
        private static int s_count;

        public static int Next() => Interlocked.Increment(ref s_count) - 1;
    }

    /// <summary>A small process-wide number per list of component types, <typeparamref name="TKey"/> being the tuple of them.</summary>
    private static class TypeList<TKey>
    {
        public static readonly int Index = TypeListCount.Next();
    }

    /// <summary>Where an entity index's data is. <see cref="Chunk"/> is null while the index is free.</summary>
    private struct EntityRecord
    {
        public Chunk? Chunk;

        /// <summary>The row in <see cref="Chunk"/>; while free, the next free index or -1.</summary>
        public int Row;

        public uint Generation;
    }
}
