using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// What a chunk's instances have in common, so that culling can answer for all of them at once (#441). Its instances are near
/// each other (<see cref="RenderWorld.MoveToAreas"/>), so its bounds are small.
/// </summary>
internal struct RenderChunk
{
    /// <summary>Casting sets are compared with this many before; a chunk with more sets lists some twice, which costs little.</summary>
    private const int RecentSets = 16;

    private uint _tick;
    private int _count;
    private int _setChanges;

    /// <summary>The bounds of the drawn instances, and of those that cast shadows.</summary>
    public Aabb Bounds, CasterBounds;

    /// <summary>The instances that are visible and ready.</summary>
    public int Drawn;

    /// <summary>The casting surfaces of all of them.</summary>
    public int Casters;

    /// <summary>Beyond this distance every instance is out of its range; infinite when one has no end.</summary>
    public float End;

    /// <summary>An instance has a visibility range, so that one that is out of view may also be out of range.</summary>
    public bool HasRanges;

    /// <summary>An instance needs the main thread or casts from beyond its range: go through the rows.</summary>
    public bool ByRow;

    private int[]? _castingSets;
    private int _castingSetCount;

    /// <summary>The sets of the instances that cast.</summary>
    public readonly ReadOnlySpan<int> CastingSets => _castingSets.AsSpan(0, _castingSetCount);

    /// <summary>
    /// Reads the instances again when one changed. <paramref name="tick"/> is a value of the world's clock that no later write has;
    /// <paramref name="setChanges"/> goes up when a set in use casts with other surfaces.
    /// </summary>
    public void Update(in ChunkView chunk, uint tick, RenderSetInfo[] sets, int setChanges)
    {
        // Every write to an instance goes through RenderInstance, and one that left changed the count.
        if (_count == chunk.Count && _setChanges == setChanges && !chunk.HasChanged<RenderInstance>(_tick))
            return;
        _tick = tick;
        _count = chunk.Count;
        _setChanges = setChanges;
        Bounds = CasterBounds = Aabb.Empty;
        Drawn = Casters = _castingSetCount = 0;
        End = 0f;
        HasRanges = ByRow = false;

        const RenderInstanceFlags drawn = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;
        var instances = chunk.ReadColumn<RenderInstance>();
        var bounds = chunk.ReadColumn<RenderBounds>();
        var ranges = chunk.ReadColumn<RenderRange>();
        for (var i = 0; i < instances.Length; i++)
        {
            ref readonly var instance = ref instances[i];
            var flags = instance.Flags;
            ByRow |= (flags & (RenderInstanceFlags.PerFrame | RenderInstanceFlags.AsksRange | RenderInstanceFlags.FacesCamera)) != 0;
            if ((flags & drawn) != drawn)
                continue;
            Drawn++;
            Bounds = Bounds.Merge(bounds[i].World);
            HasRanges |= (flags & RenderInstanceFlags.HasRange) != 0;
            End = MathF.Max(End, (flags & RenderInstanceFlags.HasRange) != 0 && ranges[i].End > 0f ? ranges[i].End : float.PositiveInfinity);
            var surfaces = sets[instance.Set].Casters?.Length ?? 0;
            if ((flags & RenderInstanceFlags.CastsShadows) == 0 || surfaces == 0)
                continue;
            Casters += surfaces;
            CasterBounds = CasterBounds.Merge(bounds[i].World);
            ByRow |= (flags & RenderInstanceFlags.HasRange) != 0 && MeshRenderer.CasterPasses(instance.CasterLod, castsFine: false) != 0;
            AddCastingSet(instance.Set);
        }
    }

    /// <summary>Forgets the instances. The list of sets is made here, so that the first caster in a chunk allocates nothing in the middle of a game.</summary>
    public void Reset() => this = new RenderChunk { _castingSets = _castingSets ?? new int[4] };

    private void AddCastingSet(int set)
    {
        var sets = _castingSets!;
        for (var i = _castingSetCount - 1; i >= Math.Max(0, _castingSetCount - RecentSets); i--)
            if (sets[i] == set)
                return;
        if (_castingSetCount == sets.Length)
            Array.Resize(ref _castingSets, sets.Length * 2);
        _castingSets![_castingSetCount++] = set;
    }
}

/// <content>The instances' chunks, listed again only when rows moved, and what each has in common.</content>
internal sealed partial class RenderWorld
{
    private readonly RenderRows _rows = new();
    private ChunkView[] _chunks = [];
    private RenderChunk[] _shared = []; // by Chunk.Id: what a chunk knows stays when others come and go
    private int _rowsVersion = -1;
    private RenderCulling? _sharedOf;

    /// <summary>The instances' columns, valid until <see cref="RowVersion"/> changes.</summary>
    public RenderRows Rows
    {
        get
        {
            if (_rowsVersion == RowVersion)
                return _rows;
            _rowsVersion = RowVersion;
            _rows.Clear();
            foreach (var chunk in _instances)
            {
                if (_rows.Chunks == _chunks.Length)
                    Array.Resize(ref _chunks, Math.Max(16, _chunks.Length * 2));
                if (chunk.Chunk.Id + 1 >= _shared.Length) // also the chunk the world keeps spare
                {
                    var length = _shared.Length;
                    Array.Resize(ref _shared, Math.Max(chunk.Chunk.Id + 2, length * 2));
                    foreach (ref var shared in _shared.AsSpan(length))
                        shared.Reset();
                }

                _chunks[_rows.Chunks] = chunk;
                _rows.Add(chunk);
            }

            return _rows;
        }
    }

    /// <summary>Chunk <paramref name="chunk"/> of <see cref="Rows"/>.</summary>
    public ref readonly ChunkView ChunkAt(int chunk) => ref _chunks[chunk];

    /// <summary>
    /// Prepares <see cref="Shared"/> for <paramref name="culling"/>, whose sets it depends on. Returns a value of the change clock that
    /// is older than any later write.
    /// </summary>
    public uint BeginShared(RenderCulling culling)
    {
        if (!ReferenceEquals(_sharedOf, culling))
        {
            foreach (ref var shared in _shared.AsSpan())
                shared.Reset();
            _sharedOf = culling;
        }

        var tick = _entities.ChangeTick;
        _entities.AdvanceChangeTick();
        return tick;
    }

    /// <summary>What the instances of chunk <paramref name="chunk"/> of <see cref="Rows"/> have in common. One thread per chunk.</summary>
    public ref readonly RenderChunk Shared(int chunk, uint tick, RenderSetInfo[] sets, int setChanges)
    {
        ref readonly var view = ref _chunks[chunk];
        ref var shared = ref _shared[view.Chunk.Id];
        shared.Update(view, tick, sets, setChanges);
        return ref shared;
    }

    /// <summary>The meshes in use when the instances were at <see cref="MeshesVersion"/>, by place in the renderer's table.</summary>
    public List<int> Meshes { get; } = [];

    public int MeshesVersion { get; set; } = -1;
}
