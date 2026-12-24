using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// Puts an entity into <see cref="NearbyEntities"/>, or into <see cref="NearbyEntities2D"/> when it has a <see cref="LocalTransform2D"/>, so that systems
/// can ask what is near a place (docs/engine/nearby-entities.md).
/// </summary>
/// <param name="layers">The layers it is on, one bit each.</param>
[Component]
public struct Findable(uint layers)
{
    /// <summary>The layers it is on, one bit each: a query names those it looks for.</summary>
    public uint Layers = layers;

    /// <summary>On the first layer.</summary>
    public Findable()
        : this(1)
    {
    }
}

/// <summary>An entity that a query of <see cref="NearbyEntities"/> found.</summary>
public readonly struct NearbyEntity
{
    private readonly SpatialHit _hit; // nothing else: spans of the one are read as spans of the other

    internal NearbyEntity(in SpatialHit hit) => _hit = hit;

    /// <summary>The entity. It may have been despawned since the grid was built.</summary>
    public Entity Entity => Entity.FromBits(_hit.Id);

    /// <summary>Where it was then.</summary>
    public Vector3 Position => _hit.Position;

    /// <summary>The square of its distance from the middle of what was asked about.</summary>
    public float DistanceSquared => _hit.DistanceSquared;
}

/// <summary>
/// The <see cref="Findable"/> entities with a <see cref="LocalTransform"/> by where they are: a resource for systems that ask what is near a place, such as what an enemy
/// sees or whom an explosion hits (docs/engine/nearby-entities.md). The scene tree fills it before the systems of each <see cref="Schedule.FixedUpdate"/>, so it holds
/// where things were when the step began. Any number of systems can ask at once, and nothing allocates.
/// </summary>
/// <example><code>
/// [System(Schedule.FixedUpdate)]
/// static void Look(ref Guard guard, in LocalTransform transform, Entity self, Res&lt;NearbyEntities&gt; nearby) =&gt;
///     guard.Target = nearby.Value.TryFindNearest(transform.Translation, 20f, out var found, Layers.Players, except: self) ? found.Entity : Entity.Null;
/// </code></example>
public sealed class NearbyEntities
{
    private readonly SpatialGrid _grid = new();
    private readonly NearbyGather _gather;

    /// <summary>Empty, until <see cref="Rebuild(World, WorldCell)"/>. The scene tree's world has one.</summary>
    public NearbyEntities() => _gather = new NearbyGather(_grid, flat: false);

    /// <summary>
    /// The edge of a grid cell in metres, from the next build on. Queries are fastest when it is about the radius that most of them have; what they find does not
    /// depend on it.
    /// </summary>
    public float CellSize
    {
        get;
        set
        {
            NearbyGather.ThrowIfNotASize(value);
            field = value;
        }
    } = 8f;

    /// <summary>Entities in the grid.</summary>
    public int Count => _grid.Count;

    /// <summary>
    /// Fills the grid with where the entities are now. For a world without a scene tree, and for the rare system that has to see what moved within a step.
    /// </summary>
    /// <param name="world">The world. Within a schedule, only for a system that has the <see cref="World"/> as a parameter: no other runs beside it.</param>
    /// <param name="origin">The cell that positions are relative to: <see cref="World3D.OriginCell"/>.</param>
    public void Rebuild(World world, WorldCell origin = default)
    {
        ArgumentNullException.ThrowIfNull(world);
        Rebuild(world, origin, null);
    }

    internal void Rebuild(World world, WorldCell origin, JobScheduler? jobs) => _gather.Run(world, origin, CellSize, jobs);

    /// <summary>What is within <paramref name="radius"/> of <paramref name="center"/>, in no particular order but the same in every run.</summary>
    /// <param name="center">In world coordinates, as the physics.</param>
    /// <param name="radius">In metres.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    public Found FindInRadius(Vector3 center, float radius, uint layers = uint.MaxValue) => new(_grid.InRadius(center, radius, layers));

    /// <summary>What is in the box from <paramref name="min"/> to <paramref name="max"/>, in no particular order but the same in every run.</summary>
    /// <param name="min">The corner with the smallest coordinates.</param>
    /// <param name="max">The corner with the largest.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    public Found FindInBox(Vector3 min, Vector3 max, uint layers = uint.MaxValue) => new(_grid.InBox(min, max, layers));

    /// <summary>The nearest entities, nearest first: as many as <paramref name="found"/> has room for.</summary>
    /// <param name="center">In world coordinates.</param>
    /// <param name="radius">None farther away than this, in metres.</param>
    /// <param name="found">Where they are written, such as <c>stackalloc NearbyEntity[8]</c>.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    /// <param name="except">Not this one: the entity that asks.</param>
    /// <returns>How many were found.</returns>
    public int FindNearest(Vector3 center, float radius, Span<NearbyEntity> found, uint layers = uint.MaxValue, Entity except = default) =>
        NearbyGather.Nearest(_grid, center, radius, found, layers, except);

    /// <summary>The nearest entity; false without one.</summary>
    /// <param name="center">In world coordinates.</param>
    /// <param name="radius">None farther away than this, in metres.</param>
    /// <param name="found">The entity.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    /// <param name="except">Not this one: the entity that asks.</param>
    public bool TryFindNearest(Vector3 center, float radius, out NearbyEntity found, uint layers = uint.MaxValue, Entity except = default)
    {
        found = default;
        return FindNearest(center, radius, new Span<NearbyEntity>(ref found), layers, except) > 0;
    }

    /// <summary>What a query finds, for <c>foreach</c>.</summary>
    public ref struct Found
    {
        private SpatialGrid.Hits _hits;

        internal Found(SpatialGrid.Hits hits) => _hits = hits;

        /// <summary>The entity it is at.</summary>
        public readonly NearbyEntity Current => new(_hits.Current);

        /// <summary>Goes on to the next; false after the last.</summary>
        public bool MoveNext() => _hits.MoveNext();

        /// <summary>Itself.</summary>
        public readonly Found GetEnumerator() => this;
    }
}

/// <summary>An entity that a query of <see cref="NearbyEntities2D"/> found.</summary>
public readonly struct NearbyEntity2D
{
    private readonly SpatialHit _hit; // nothing else: spans of the one are read as spans of the other

    internal NearbyEntity2D(in SpatialHit hit) => _hit = hit;

    /// <summary>The entity. It may have been despawned since the grid was built.</summary>
    public Entity Entity => Entity.FromBits(_hit.Id);

    /// <summary>Where it was then.</summary>
    public Vector2 Position => new(_hit.Position.X, _hit.Position.Y);

    /// <summary>The square of its distance from the middle of what was asked about.</summary>
    public float DistanceSquared => _hit.DistanceSquared;
}

/// <summary>As <see cref="NearbyEntities"/>, for the <see cref="Findable"/> entities on the canvas: those with a <see cref="LocalTransform2D"/>.</summary>
public sealed class NearbyEntities2D
{
    private readonly SpatialGrid _grid = new();
    private readonly NearbyGather _gather;

    /// <summary>Empty, until <see cref="Rebuild(World)"/>. The scene tree's world has one.</summary>
    public NearbyEntities2D() => _gather = new NearbyGather(_grid, flat: true);

    /// <inheritdoc cref="NearbyEntities.CellSize"/>
    /// <remarks>In pixels.</remarks>
    public float CellSize
    {
        get;
        set
        {
            NearbyGather.ThrowIfNotASize(value);
            field = value;
        }
    } = 128f;

    /// <summary>Entities in the grid.</summary>
    public int Count => _grid.Count;

    /// <summary>
    /// Fills the grid with where the entities are now. For a world without a scene tree, and for the rare system that has to see what moved within a step.
    /// </summary>
    /// <param name="world">The world. Within a schedule, only for a system that has the <see cref="World"/> as a parameter: no other runs beside it.</param>
    public void Rebuild(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Rebuild(world, null);
    }

    internal void Rebuild(World world, JobScheduler? jobs) => _gather.Run(world, default, CellSize, jobs);

    /// <summary>What is within <paramref name="radius"/> of <paramref name="center"/>, in no particular order but the same in every run.</summary>
    /// <param name="center">On the canvas.</param>
    /// <param name="radius">In pixels.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    public Found FindInRadius(Vector2 center, float radius, uint layers = uint.MaxValue) => new(_grid.InRadius(new Vector3(center, 0f), radius, layers));

    /// <summary>What is in the rectangle from <paramref name="min"/> to <paramref name="max"/>, in no particular order but the same in every run.</summary>
    /// <param name="min">The corner with the smallest coordinates.</param>
    /// <param name="max">The corner with the largest.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    public Found FindInRect(Vector2 min, Vector2 max, uint layers = uint.MaxValue) => new(_grid.InBox(new Vector3(min, 0f), new Vector3(max, 0f), layers));

    /// <summary>The nearest entities, nearest first: as many as <paramref name="found"/> has room for.</summary>
    /// <param name="center">On the canvas.</param>
    /// <param name="radius">None farther away than this, in pixels.</param>
    /// <param name="found">Where they are written, such as <c>stackalloc NearbyEntity2D[8]</c>.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    /// <param name="except">Not this one: the entity that asks.</param>
    /// <returns>How many were found.</returns>
    public int FindNearest(Vector2 center, float radius, Span<NearbyEntity2D> found, uint layers = uint.MaxValue, Entity except = default) =>
        NearbyGather.Nearest(_grid, new Vector3(center, 0f), radius, found, layers, except);

    /// <summary>The nearest entity; false without one.</summary>
    /// <param name="center">On the canvas.</param>
    /// <param name="radius">None farther away than this, in pixels.</param>
    /// <param name="found">The entity.</param>
    /// <param name="layers">Only entities on one of these layers.</param>
    /// <param name="except">Not this one: the entity that asks.</param>
    public bool TryFindNearest(Vector2 center, float radius, out NearbyEntity2D found, uint layers = uint.MaxValue, Entity except = default)
    {
        found = default;
        return FindNearest(center, radius, new Span<NearbyEntity2D>(ref found), layers, except) > 0;
    }

    /// <summary>What a query finds, for <c>foreach</c>.</summary>
    public ref struct Found
    {
        private SpatialGrid.Hits _hits;

        internal Found(SpatialGrid.Hits hits) => _hits = hits;

        /// <summary>The entity it is at.</summary>
        public readonly NearbyEntity2D Current => new(_hits.Current);

        /// <summary>Goes on to the next; false after the last.</summary>
        public bool MoveNext() => _hits.MoveNext();

        /// <summary>Itself.</summary>
        public readonly Found GetEnumerator() => this;
    }
}

/// <summary>Copies the places of the <see cref="Findable"/> entities into a grid, on the job workers when there are many.</summary>
internal sealed class NearbyGather(SpatialGrid grid, bool flat) : IJobChunk
{
    private const int EntitiesForJobs = 8192;

    private ChunkView[] _chunks = new ChunkView[16];
    private int[] _first = new int[16]; // the item of each chunk's first row
    private int _chunkCount;
    private Query? _query;
    private World? _world;
    private WorldCell _origin;

    public static void ThrowIfNotASize(float value)
    {
        if (!(value > 0f && float.IsFinite(value)))
            throw new ArgumentOutOfRangeException(nameof(value), value, "The size of a cell has to be more than 0.");
    }

    public static int Nearest<T>(SpatialGrid grid, Vector3 center, float radius, Span<T> found, uint layers, Entity except)
        where T : unmanaged =>
        radius >= 0f ? grid.Nearest(center, radius * radius, layers, new Other(except.Bits), MemoryMarshal.Cast<T, SpatialHit>(found)) : 0;

    public void Run(World world, WorldCell origin, float cellSize, JobScheduler? jobs)
    {
        if (!ReferenceEquals(_world, world))
            (_world, _query) = (world, flat ? world.Query<Findable, LocalTransform2D>() : world.Query<Findable, LocalTransform>());

        _origin = origin;
        _chunkCount = 0;
        var count = 0;
        foreach (var chunk in _query!)
        {
            // A large chunk is gathered in pieces, so that no thread waits for another.
            for (var row = 0; row < chunk.Count; row += chunk.SliceRows)
            {
                if (_chunkCount == _chunks.Length)
                {
                    Array.Resize(ref _chunks, _chunkCount * 2);
                    Array.Resize(ref _first, _chunkCount * 2);
                }

                var rows = Math.Min(chunk.SliceRows, chunk.Count - row);
                _chunks[_chunkCount] = chunk.Slice(row, rows);
                _first[_chunkCount++] = count;
                count += rows;
            }
        }

        if (count == 0 && grid.Count == 0)
            return;
        using var scope = NearbyMarkers.Build.Auto();
        grid.Begin(count);
        if (count >= EntitiesForJobs)
            (jobs ?? Jobs.Shared).Schedule(_chunkCount, this, default, NearbyMarkers.Job).Complete();
        else
            for (var i = 0; i < _chunkCount; i++)
                Execute(i, 0);
        grid.Build(cellSize, jobs);
        Array.Clear(_chunks, 0, _chunkCount); // holds on to no chunk
    }

    public void Execute(int chunk, int thread)
    {
        ref readonly var view = ref _chunks[chunk];
        var first = _first[chunk];
        var items = grid.Items.Slice(first, view.Count);
        var findable = view.ReadColumn<Findable>();
        MemoryMarshal.Cast<Entity, ulong>(view.Entities).CopyTo(grid.Ids[first..]);
        if (view.Has<Parent>())
        {
            for (var i = 0; i < items.Length; i++)
                items[i] = new SpatialItem { Position = flat ? new Vector3(EntityPlace.In2D(view, i), 0f) : EntityPlace.In3D(view, i, _origin), Layers = findable[i].Layers };
        }
        else if (flat)
        {
            var places = view.ReadColumn<LocalTransform2D>();
            for (var i = 0; i < items.Length; i++)
                items[i] = new SpatialItem { Position = new Vector3(places[i].Translation, 0f), Layers = findable[i].Layers };
        }
        else
        {
            var places = view.ReadColumn<LocalTransform>();
            for (var i = 0; i < items.Length; i++)
                items[i] = new SpatialItem { Position = places[i].Translation + EntityPlace.CellOffset(view, i, _origin), Layers = findable[i].Layers };
        }
    }

    private readonly struct Other(ulong except) : ISpatialFilter
    {
        public bool Takes(ulong id) => id != except;
    }
}
