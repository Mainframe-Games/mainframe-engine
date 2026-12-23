using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What culling needs to know of a <see cref="RenderSet"/>: the levels of detail of each of its draws.</summary>
internal struct RenderSetInfo
{
    /// <summary>Per colour draw (a surface, a next pass, an overlay): the surface's coarser levels.</summary>
    public LodRange[][] Draws;

    /// <summary>Per casting surface: its coarser levels.</summary>
    public LodRange[][] Casters;

    /// <summary>The most levels any draw has (1 without levels of detail).</summary>
    public int Levels;

    /// <summary>The colour draws cannot be batched (a blended material sorts by depth): seen instances go one by one.</summary>
    public bool OneByOne;
}

/// <summary>What one view compares every instance with.</summary>
internal struct CullLens
{
    public Frustum Frustum;
    public Vector3 CameraPosition;
    public float LodPixelScale;
    public bool LodPerspective;
    public float LodThreshold;
    public bool CollectCasters;

    /// <summary>The error a level of detail may have at <paramref name="bounds"/>.</summary>
    public readonly float AllowedError(in Aabb bounds, in RenderRange range) =>
        LodSelection.AllowedError(LodPixelScale, LodPerspective, LodSelection.Distance(CameraPosition, bounds), range.MaxScale, LodThreshold, range.LodBias);
}

/// <summary>Instances of one draw of one set at one level of detail: <see cref="First"/> to <see cref="First"/> + <see cref="Count"/>.</summary>
internal struct RenderBatch
{
    public int Set;
    public int Draw;
    public int Lod;
    public int Count;
    public int First;

    /// <summary>The next free place while instances are handed to slices.</summary>
    public int Next;

    /// <summary>The draw's instances need their decal mask.</summary>
    public bool Decals;

    /// <summary>The instances' nodes are told the level they draw at (<see cref="GeometryInstance3D.RenderLod"/>).</summary>
    public bool ReportsLod;
}

/// <summary>One placed instance of a view's colour draws.</summary>
internal struct ViewInstance
{
    public Matrix4x4 Model;

    /// <summary>The node's place in <see cref="RenderWorld.NodeAt"/>.</summary>
    public int Node;
    public uint ObjectId;

    /// <summary>The view's decals the instance receives (G6.5: bits into <see cref="MeshViewDraws.Decals"/>).</summary>
    public uint DecalMask;
}

/// <summary>A row a view has to handle on the main thread.</summary>
/// <param name="Row">The row, for <see cref="RenderCulling.Read{T}"/>.</param>
/// <param name="ColourOnly">Range, frustum and casters are done: only its colour draws are left.</param>
internal readonly record struct OneByOneRow(int Row, bool ColourOnly);

/// <summary>
/// Culls a <see cref="RenderWorld"/>'s instances for a view or a shadow pass on all cores (#362,
/// docs/rendering/render-world.md#culling), without a GPU. The rows are split into slices of whole chunks. Workers test each row
/// and count it into the batches (set, draw, level of detail) of its slice; the main thread adds the slices up and gives every
/// batch a range of places; workers then write the instances into them. The result does not depend on the worker count.
/// </summary>
/// <remarks>One caller at a time (the render thread). Allocation-free once its arrays have grown.</remarks>
/// <param name="jobs">The workers to use; the engine's when null.</param>
internal sealed unsafe class RenderCulling(JobScheduler? jobs = null) : IJobChunk
{
    /// <summary>Rows a slice has at least: fewer cost more to hand out than to test.</summary>
    private const int SliceRows = 2048;

    private const RenderInstanceFlags Drawn = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;

    private enum Step
    {
        Meshes,
        View,
        Casters,
        PlaceView,
        PlaceCasters,
    }

    private struct Seen
    {
        public int Row;
        public int Group;
    }

    // A batch's share of one slice. A set's groups are together: draw × levels + level.
    private struct Group
    {
        public int Set;
        public int Draw;
        public int Lod;
        public int Count;
        public int Next;
        public bool Decals;
        public bool ReportsLod;
    }

    private sealed class Slice
    {
        public int FirstChunk, ChunkCount;
        public Seen[] Seen = [];
        public int SeenCount;
        public Group[] Groups = new Group[16];
        public int GroupCount;
        public int[] Touched = new int[8];
        public int TouchedCount;
        public OneByOneRow[] OneByOne = new OneByOneRow[8];
        public int OneByOneCount;
        public Aabb CasterBounds;
        public int Instances, Culled, OutOfRange, Casters, DecalInstances;
    }

    // Finds a set's groups in the slice a thread is on: an entry counts when its stamp is the slice's.
    private sealed class SetMap
    {
        public int[] Stamps = [];
        public int[] Places = [];
        public int[] Touched = [];
        public int Stamp;

        public void Fit(int sets)
        {
            if (Stamps.Length >= sets)
                return;
            Array.Resize(ref Stamps, sets);
            Array.Resize(ref Places, sets);
            Array.Resize(ref Touched, sets);
        }

        public void Next()
        {
            if (++Stamp != int.MaxValue)
                return;
            Array.Clear(Stamps);
            Array.Clear(Touched);
            Stamp = 1;
        }
    }

    private RenderSetInfo[] _sets = new RenderSetInfo[64];
    private ChunkView[] _chunks = new ChunkView[16];
    private int _chunkCount;
    private Slice[] _slices = [];
    private int _sliceCount;
    private SetMap[] _maps = [];
    private readonly SetMap _merge = new();
    private RenderBatch[] _batches = new RenderBatch[64];
    private int _batchCount;
    private ulong[] _keys = new ulong[64];
    private int[] _order = new int[64];
    private int _orderCount;
    private int[] _touched = new int[64];
    private int _touchedCount;

    private Step _step;
    private RenderWorld? _world;
    private CullLens _lens;
    private Frustum _passFrustum;
    private Vector3 _lightPosition;
    private float _lightRange;
    private byte _passMask;
    private Aabb[]? _sliceBounds;
    private byte[] _meshes = [];
    private DecalSelection? _decals;
    private void* _target;

    /// <summary>The batches of the last cull; those without instances have a <see cref="RenderBatch.Count"/> of 0.</summary>
    public Span<RenderBatch> Batches => _batches.AsSpan(0, _batchCount);

    /// <summary>The sets the last cull found instances or casters of.</summary>
    public ReadOnlySpan<int> TouchedSets => _touched.AsSpan(0, _touchedCount);

    public int SliceCount => _sliceCount;

    // The last view's counts.
    public int Instances { get; private set; }
    public int Culled { get; private set; }
    public int OutOfRange { get; private set; }

    /// <summary>Casting surfaces of the last view's casters (in every pass they may cast into).</summary>
    public int CasterCount { get; private set; }
    public Aabb CasterBounds { get; private set; }

    /// <summary>Instances of the last <see cref="PlaceView"/> that a decal touches.</summary>
    public int DecalInstances { get; private set; }

    /// <summary>Tells the culling about set <paramref name="set"/>.</summary>
    public void SetInfo(int set, in RenderSetInfo info)
    {
        if (set >= _sets.Length)
            Array.Resize(ref _sets, Math.Max(_sets.Length * 2, set + 1));
        _sets[set] = info;
    }

    /// <summary>Marks in <paramref name="used"/>, by mesh slot, the meshes of every instance that could be drawn.</summary>
    public void FindMeshes(RenderWorld world, byte[] used)
    {
        Collect(world);
        _meshes = used;
        Run(Step.Meshes);
        Release();
    }

    /// <summary>
    /// Tests every row for a view. Read the results, then call <see cref="PlaceView"/>, and <see cref="Release"/> at the end;
    /// the world must not gain or lose instances until then. Run it again when a set it <see cref="TouchedSets">touched</see> changed.
    /// </summary>
    public void CullView(RenderWorld world, in CullLens lens)
    {
        Collect(world);
        _lens = lens;
        Run(Step.View);
        Instances = Culled = OutOfRange = CasterCount = 0;
        var bounds = Aabb.Empty;
        foreach (var slice in _slices.AsSpan(0, _sliceCount))
        {
            Instances += slice.Instances;
            Culled += slice.Culled;
            OutOfRange += slice.OutOfRange;
            CasterCount += slice.Casters;
            if (!slice.CasterBounds.IsEmpty)
                bounds = bounds.Merge(slice.CasterBounds);
        }

        CasterBounds = bounds;
        Merge();
    }

    /// <summary>The bounds of each slice's casters after <see cref="CullView"/>: a pass that misses them skips the slice.</summary>
    public void CopyCasterBounds(ref Aabb[] bounds)
    {
        if (bounds.Length < _sliceCount)
            bounds = new Aabb[Math.Max(_sliceCount, bounds.Length * 2)];
        for (var i = 0; i < _sliceCount; i++)
            bounds[i] = _slices[i].CasterBounds;
    }

    /// <summary>
    /// Tests every casting row for a shadow pass of the view <paramref name="lens"/> belongs to. <paramref name="sliceBounds"/>
    /// (<see cref="CopyCasterBounds"/>) only when the world has not changed since. Then give the batches their order with
    /// <see cref="Order"/>, call <see cref="PlaceCasters"/> and <see cref="Release"/>.
    /// </summary>
    public void CullCasters(RenderWorld world, in CullLens lens, in ShadowPass pass, Aabb[]? sliceBounds)
    {
        Collect(world);
        _lens = lens;
        _passFrustum = pass.Frustum;
        _lightPosition = pass.LightPosition;
        _lightRange = pass.LightRange;
        _passMask = pass.Coarse ? MeshRenderer.CoarsePasses : MeshRenderer.FinePasses;
        _sliceBounds = sliceBounds;
        Run(Step.Casters);
        _sliceBounds = null;
        Merge();
    }

    /// <summary>Gives the batches their places in the order they were found; returns how many instances there are.</summary>
    public int Assign()
    {
        var first = 0;
        foreach (ref var batch in Batches)
        {
            batch.First = batch.Next = first;
            first += batch.Count;
        }

        AssignSlices();
        return first;
    }

    /// <summary>Adds a batch to the order <see cref="AssignOrdered"/> places them in.</summary>
    public void Order(int batch, ulong key)
    {
        if (_orderCount == _keys.Length)
        {
            Array.Resize(ref _keys, _keys.Length * 2);
            Array.Resize(ref _order, _order.Length * 2);
        }

        _keys[_orderCount] = key;
        _order[_orderCount++] = batch;
    }

    /// <summary>
    /// Gives the ordered batches their places by key, so instances one draw can take are next to each other. Returns the
    /// batches' order; <paramref name="count"/> is how many instances they have.
    /// </summary>
    public ReadOnlySpan<int> AssignOrdered(out int count)
    {
        var order = _order.AsSpan(0, _orderCount);
        _keys.AsSpan(0, _orderCount).Sort(order);
        count = 0;
        foreach (var index in order)
        {
            ref var batch = ref _batches[index];
            batch.First = batch.Next = count;
            count += batch.Count;
        }

        AssignSlices();
        return order;
    }

    /// <summary>Writes the view's instances to their places from <paramref name="target"/> on.</summary>
    public void PlaceView(ViewInstance* target, DecalSelection? decals)
    {
        _target = target;
        _decals = decals is { Count: > 0 } ? decals : null;
        Run(Step.PlaceView);
        _target = null;
        _decals = null;
        DecalInstances = 0;
        foreach (var slice in _slices.AsSpan(0, _sliceCount))
            DecalInstances += slice.DecalInstances;
    }

    /// <summary>Writes the pass's instances to their places from <paramref name="target"/> on.</summary>
    public void PlaceCasters(MeshInstanceData* target)
    {
        _target = target;
        Run(Step.PlaceCasters);
        _target = null;
    }

    /// <summary>Slice <paramref name="slice"/>'s rows for the main thread.</summary>
    public ReadOnlySpan<OneByOneRow> OneByOne(int slice) => _slices[slice].OneByOne.AsSpan(0, _slices[slice].OneByOneCount);

    /// <summary>A row's value of <typeparamref name="T"/>, until <see cref="Release"/>.</summary>
    public ref readonly T Read<T>(int row) where T : unmanaged => ref _chunks[row >> 16].ReadColumn<T>()[row & 0xFFFF];

    /// <summary>The rows of <paramref name="slice"/> that draw, each once.</summary>
    public SeenRows RowsOf(int slice) => new(_slices[slice]);

    /// <summary>Lets go of the world's chunks.</summary>
    public void Release()
    {
        Array.Clear(_chunks, 0, _chunkCount);
        _chunkCount = 0;
        _world = null;
    }

    /// <summary>Enumerates the rows of a slice that a view draws, each once however many surfaces it has.</summary>
    public ref struct SeenRows
    {
        private readonly Slice _slice;
        private int _index;

        internal SeenRows(object slice)
        {
            _slice = (Slice)slice;
            _index = -1;
        }

        public readonly SeenRows GetEnumerator() => this;

        public readonly int Current => _slice.Seen[_index].Row;

        public bool MoveNext()
        {
            while (++_index < _slice.SeenCount)
                if (_index == 0 || _slice.Seen[_index].Row != _slice.Seen[_index - 1].Row)
                    return true;
            return false;
        }
    }

    private void Collect(RenderWorld world)
    {
        _world = world;
        _chunkCount = _sliceCount = _orderCount = 0;
        Slice? slice = null;
        var rows = 0;
        foreach (var chunk in world.Instances)
        {
            if (_chunkCount == _chunks.Length)
                Array.Resize(ref _chunks, _chunks.Length * 2);
            if (slice is null || rows >= SliceRows)
            {
                if (_sliceCount == _slices.Length)
                {
                    Array.Resize(ref _slices, Math.Max(4, _slices.Length * 2));
                    for (var i = _sliceCount; i < _slices.Length; i++)
                        _slices[i] = new Slice();
                }

                slice = _slices[_sliceCount++];
                slice.FirstChunk = _chunkCount;
                slice.ChunkCount = 0;
                rows = 0;
            }

            _chunks[_chunkCount++] = chunk;
            slice.ChunkCount++;
            rows += chunk.Count;
        }
    }

    private void Run(Step step)
    {
        _step = step;
        if (_sliceCount > 1)
        {
            var threads = (jobs ?? Jobs.Shared).ThreadSlots;
            if (_maps.Length < threads)
            {
                var from = _maps.Length;
                Array.Resize(ref _maps, threads);
                for (var i = from; i < threads; i++)
                    _maps[i] = new SetMap();
            }
        }
        else if (_maps.Length == 0)
        {
            _maps = [new SetMap()];
        }

        foreach (var map in _maps)
            map.Fit(_sets.Length);
        if (_sliceCount == 1)
            Execute(0, 0); // a small world: not worth waking a worker for
        else
            (jobs ?? Jobs.Shared).Schedule(_sliceCount, this, default, EngineMarkers.Culling).Complete();
    }

    /// <inheritdoc/>
    public void Execute(int chunk, int thread)
    {
        var slice = _slices[chunk];
        switch (_step)
        {
            case Step.Meshes: FindMeshes(slice); break;
            case Step.View: CullView(slice, _maps[thread]); break;
            case Step.Casters: CullCasters(slice, _maps[thread], chunk); break;
            case Step.PlaceView: PlaceView(slice); break;
            default: PlaceCasters(slice); break;
        }
    }

    private void FindMeshes(Slice slice)
    {
        var used = _meshes;
        for (var c = slice.FirstChunk; c < slice.FirstChunk + slice.ChunkCount; c++)
            foreach (ref readonly var instance in _chunks[c].ReadColumn<RenderInstance>())
                if ((instance.Flags & Drawn) == Drawn && used[instance.Mesh] == 0)
                    used[instance.Mesh] = 1; // threads may both write the same 1
    }

    private static void Begin(Slice slice, SetMap map)
    {
        slice.SeenCount = slice.GroupCount = slice.TouchedCount = slice.OneByOneCount = 0;
        slice.Instances = slice.Culled = slice.OutOfRange = slice.Casters = slice.DecalInstances = 0;
        slice.CasterBounds = Aabb.Empty;
        map.Next();
    }

    private void CullView(Slice slice, SetMap map)
    {
        Begin(slice, map);
        ref readonly var lens = ref _lens;
        var camera = lens.CameraPosition;
        var frustum = lens.Frustum;
        var casterBounds = Aabb.Empty;
        for (var c = slice.FirstChunk; c < slice.FirstChunk + slice.ChunkCount; c++)
        {
            var instances = _chunks[c].ReadColumn<RenderInstance>();
            var allBounds = _chunks[c].ReadColumn<RenderBounds>();
            var ranges = _chunks[c].ReadColumn<RenderRange>();
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var flags = instance.Flags;
                if ((flags & Drawn) != Drawn)
                {
                    if ((flags & RenderInstanceFlags.PerFrame) != 0)
                        AddOneByOne(slice, c << 16 | i, colourOnly: false);
                    continue;
                }

                slice.Instances++;
                ref readonly var bounds = ref allBounds[i].World;
                ref readonly var range = ref ranges[i];
                var inRange = true;
                if ((flags & (RenderInstanceFlags.AsksRange | RenderInstanceFlags.HasRange)) != 0)
                {
                    var distance = Vector3.Distance(camera, bounds.Center);
                    inRange = GeometryInstance3D.IsInVisibilityRange(distance, range.Begin, range.End);
                    if ((flags & RenderInstanceFlags.AsksRange) != 0 || inRange && (flags & RenderInstanceFlags.Fades) != 0 && range.IsFading(distance))
                    {
                        AddOneByOne(slice, c << 16 | i, colourOnly: false);
                        continue;
                    }
                }

                ref readonly var set = ref _sets[instance.Set];
                if (lens.CollectCasters && (flags & RenderInstanceFlags.CastsShadows) != 0 && set.Casters.Length > 0
                    && MeshRenderer.CasterPasses(instance.CasterLod, inRange) != 0)
                {
                    slice.Casters += set.Casters.Length;
                    casterBounds = casterBounds.Merge(bounds);
                    Touch(slice, map, instance.Set);
                }

                if (!inRange)
                {
                    slice.OutOfRange++;
                    continue;
                }

                if (!frustum.Intersects(bounds))
                {
                    slice.Culled++;
                    continue;
                }

                if (set.OneByOne)
                {
                    Touch(slice, map, instance.Set);
                    AddOneByOne(slice, c << 16 | i, colourOnly: true);
                    continue;
                }

                Count(slice, map, instance.Set, set.Draws, set.Levels, c << 16 | i, set.Levels > 1 ? lens.AllowedError(bounds, range) : 0f);
            }
        }

        slice.CasterBounds = casterBounds;
    }

    private void CullCasters(Slice slice, SetMap map, int index)
    {
        Begin(slice, map);
        ref readonly var lens = ref _lens;
        var camera = lens.CameraPosition;
        var frustum = _passFrustum;
        if (_sliceBounds is { } sliceBounds && !frustum.Intersects(sliceBounds[index]))
            return;
        for (var c = slice.FirstChunk; c < slice.FirstChunk + slice.ChunkCount; c++)
        {
            var instances = _chunks[c].ReadColumn<RenderInstance>();
            var allBounds = _chunks[c].ReadColumn<RenderBounds>();
            var ranges = _chunks[c].ReadColumn<RenderRange>();
            const RenderInstanceFlags casts = Drawn | RenderInstanceFlags.CastsShadows;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var flags = instance.Flags;
                if ((flags & (casts | RenderInstanceFlags.AsksRange)) != casts)
                    continue; // one whose node is asked is in the view's own list of casters
                ref readonly var bounds = ref allBounds[i].World;
                if (_lightRange > 0f && !MeshRenderer.SphereIntersects(bounds, _lightPosition, _lightRange))
                    continue;
                if (!frustum.Intersects(bounds))
                    continue;
                ref readonly var range = ref ranges[i];
                var inRange = true;
                if ((flags & RenderInstanceFlags.HasRange) != 0)
                {
                    var distance = Vector3.Distance(camera, bounds.Center);
                    inRange = GeometryInstance3D.IsInVisibilityRange(distance, range.Begin, range.End);
                    if (inRange && (flags & RenderInstanceFlags.Fades) != 0 && range.IsFading(distance))
                        continue; // so is a fading one
                }

                if ((MeshRenderer.CasterPasses(instance.CasterLod, inRange) & _passMask) == 0)
                    continue;
                ref readonly var set = ref _sets[instance.Set];
                Count(slice, map, instance.Set, set.Casters, set.Levels, c << 16 | i, set.Levels > 1 ? lens.AllowedError(bounds, range) : 0f);
            }
        }
    }

    // A set that needs preparing although nothing of it is counted.
    private static void Touch(Slice slice, SetMap map, int set)
    {
        if (map.Touched[set] == map.Stamp)
            return;
        map.Touched[set] = map.Stamp;
        if (slice.TouchedCount == slice.Touched.Length)
            Array.Resize(ref slice.Touched, slice.Touched.Length * 2);
        slice.Touched[slice.TouchedCount++] = set;
    }

    // Counts a row into its set's groups, one per draw.
    private static void Count(Slice slice, SetMap map, int set, LodRange[][] draws, int levels, int row, float allowedError)
    {
        int place;
        if (map.Stamps[set] == map.Stamp)
        {
            place = map.Places[set];
        }
        else
        {
            place = AddGroups(slice, set, draws.Length, levels);
            map.Stamps[set] = map.Stamp;
            map.Places[set] = place;
        }

        if (slice.SeenCount + draws.Length > slice.Seen.Length)
            Array.Resize(ref slice.Seen, Math.Max(slice.Seen.Length * 2, SliceRows + draws.Length));
        var groups = slice.Groups;
        for (var d = 0; d < draws.Length; d++)
        {
            var group = place + d * levels + (levels > 1 ? LodSelection.Select(draws[d], allowedError) : 0);
            groups[group].Count++;
            slice.Seen[slice.SeenCount++] = new Seen { Row = row, Group = group };
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AddGroups(Slice slice, int set, int draws, int levels)
    {
        var place = slice.GroupCount;
        var count = draws * levels;
        if (place + count > slice.Groups.Length)
            Array.Resize(ref slice.Groups, Math.Max(slice.Groups.Length * 2, place + count));
        for (var i = 0; i < count; i++)
            slice.Groups[place + i] = new Group { Set = set, Draw = i / levels, Lod = i % levels };
        slice.GroupCount += count;
        return place;
    }

    private static void AddOneByOne(Slice slice, int row, bool colourOnly)
    {
        if (slice.OneByOneCount == slice.OneByOne.Length)
            Array.Resize(ref slice.OneByOne, slice.OneByOne.Length * 2);
        slice.OneByOne[slice.OneByOneCount++] = new OneByOneRow(row, colourOnly);
    }

    // The slices' groups added up into batches, and the sets they touched.
    private void Merge()
    {
        _batchCount = _touchedCount = 0;
        _merge.Fit(_sets.Length);
        _merge.Next();
        foreach (var slice in _slices.AsSpan(0, _sliceCount))
        {
            foreach (var set in slice.Touched.AsSpan(0, slice.TouchedCount))
                Touch(set);
            var groups = slice.Groups.AsSpan(0, slice.GroupCount);
            for (var g = 0; g < groups.Length;)
            {
                var set = groups[g].Set;
                Touch(set);
                if (_merge.Stamps[set] != _merge.Stamp)
                {
                    _merge.Stamps[set] = _merge.Stamp;
                    _merge.Places[set] = _batchCount;
                    for (var i = g; i < groups.Length && groups[i].Set == set; i++)
                    {
                        if (_batchCount == _batches.Length)
                            Array.Resize(ref _batches, _batches.Length * 2);
                        _batches[_batchCount++] = new RenderBatch { Set = set, Draw = groups[i].Draw, Lod = groups[i].Lod };
                    }
                }

                for (var batch = _merge.Places[set]; g < groups.Length && groups[g].Set == set; g++, batch++)
                    _batches[batch].Count += groups[g].Count;
            }
        }
    }

    private void Touch(int set)
    {
        if (_merge.Touched[set] == _merge.Stamp)
            return;
        _merge.Touched[set] = _merge.Stamp;
        if (_touchedCount == _touched.Length)
            Array.Resize(ref _touched, _touched.Length * 2);
        _touched[_touchedCount++] = set;
    }

    // Each slice's part of every batch, in slice order.
    private void AssignSlices()
    {
        foreach (var slice in _slices.AsSpan(0, _sliceCount))
        {
            var groups = slice.Groups.AsSpan(0, slice.GroupCount);
            for (var g = 0; g < groups.Length;)
            {
                var set = groups[g].Set;
                for (var index = _merge.Places[set]; g < groups.Length && groups[g].Set == set; g++, index++)
                {
                    ref var batch = ref _batches[index];
                    groups[g].Next = batch.Next;
                    groups[g].Decals = batch.Decals;
                    groups[g].ReportsLod = batch.ReportsLod;
                    batch.Next += groups[g].Count;
                }
            }
        }
    }

    private void PlaceView(Slice slice)
    {
        var target = (ViewInstance*)_target;
        var groups = slice.Groups;
        var decals = _decals;
        var last = -1;
        foreach (ref readonly var seen in slice.Seen.AsSpan(0, slice.SeenCount))
        {
            ref var group = ref groups[seen.Group];
            ref readonly var instance = ref Read<RenderInstance>(seen.Row);
            var mask = 0u;
            var firstDraw = seen.Row != last;
            last = seen.Row;
            if (decals is not null && (firstDraw || group.Decals))
            {
                mask = decals.MaskFor(Read<RenderBounds>(seen.Row).World);
                if (firstDraw && mask != 0u)
                    slice.DecalInstances++;
                if (!group.Decals)
                    mask = 0u;
            }

            if (group.ReportsLod)
            {
                var node = _world!.NodeAt(instance.Node);
                node.RenderLod = firstDraw ? group.Lod : Math.Max(node.RenderLod, group.Lod);
            }

            target[group.Next++] = new ViewInstance
            {
                Model = Read<RenderModel>(seen.Row).Value,
                Node = instance.Node,
                ObjectId = instance.ObjectId,
                DecalMask = mask,
            };
        }
    }

    private void PlaceCasters(Slice slice)
    {
        var target = (MeshInstanceData*)_target;
        var groups = slice.Groups;
        foreach (ref readonly var seen in slice.Seen.AsSpan(0, slice.SeenCount))
            target[groups[seen.Group].Next++] = new MeshInstanceData(Read<RenderModel>(seen.Row).Value, Read<RenderInstance>(seen.Row).ObjectId);
    }
}
