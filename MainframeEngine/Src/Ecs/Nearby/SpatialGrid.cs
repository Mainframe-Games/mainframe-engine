using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>What a <see cref="SpatialGrid"/> has at a point.</summary>
internal struct SpatialItem
{
    public Vector3 Position;
    public uint Layers;
}

/// <summary>An item that a query found.</summary>
internal struct SpatialHit
{
    public ulong Id;
    public Vector3 Position;
    public float DistanceSquared; // from the middle of what was asked about
}

/// <summary>Which items a search for the nearest leaves out.</summary>
internal interface ISpatialFilter
{
    bool Takes(ulong id);
}

/// <summary>
/// Points in a uniform hash grid that is built anew each time (docs/engine/nearby-entities.md, ADR 0408): a counting sort of the items by the
/// bucket of their cell, on the job workers when there are many. The cells of a row along X have buckets next to each other, so that a query
/// reads each row it touches as one run of items. Items keep their order within a bucket, so the result is the same on any number of workers.
/// Building is for one thread, queries are for any number. The buffers only grow.
/// </summary>
internal sealed class SpatialGrid
{
    private const int ItemsPerBlock = 4096;
    private const int ItemsForJobs = 8192; // fewer are sorted before the workers are awake
    private const int Parts = 64;          // buckets are sorted in this many parts, each small enough for a core's cache
    private const float MaxCell = 1 << 30;

    // As given, then sorted into the parts, then sorted by bucket.
    private SpatialItem[] _given = new SpatialItem[16], _parted = [], _items = new SpatialItem[16];
    private ulong[] _givenIds = new ulong[16], _partedIds = [], _ids = new ulong[16];
    private int[] _givenBuckets = new int[16], _partedBuckets = [];
    private int[] _start = new int[17]; // of each bucket in the items, and their number
    private int[] _blockParts = [];     // by block and part: how many items, then where they go
    private readonly int[] _partStart = new int[Parts + 1];
    private readonly CountJob _countJob;
    private readonly PartJob _partJob;
    private readonly SortJob _sortJob;
    private Cells[] _blockCells = []; // by block: the cells that its items are in
    private Cells _occupied;          // all of them: a flat world has no rows above and below
    private int _count;
    private int _mask = 15;
    private int _partShift;
    private float _cellSize = 1f;
    private float _perCell = 1f;

    public SpatialGrid()
    {
        _countJob = new CountJob(this);
        _partJob = new PartJob(this);
        _sortJob = new SortJob(this);
    }

    /// <summary>Items in the grid.</summary>
    public int Count => _count;

    /// <summary>The edge of a cell in the grid as it was built.</summary>
    public float CellSize => _cellSize;

    /// <summary>Makes room for the items of the next <see cref="Build"/>, to be written to <see cref="Items"/> and <see cref="Ids"/>.</summary>
    public void Begin(int count)
    {
        _count = count;
        Grow(ref _given, count);
        Grow(ref _givenIds, count);
        Grow(ref _givenBuckets, count);
        Grow(ref _items, count);
        Grow(ref _ids, count);
    }

    /// <summary>The items to build from, in any order that is the same each time.</summary>
    public Span<SpatialItem> Items => _given.AsSpan(0, _count);

    /// <summary>What names each of the <see cref="Items"/>.</summary>
    public Span<ulong> Ids => _givenIds.AsSpan(0, _count);

    /// <summary>Sorts the items into cells of <paramref name="cellSize"/>.</summary>
    public void Build(float cellSize, JobScheduler? scheduler)
    {
        _cellSize = cellSize;
        _perCell = 1f / cellSize;
        var buckets = 16;
        while (buckets < _count)
            buckets <<= 1;
        _mask = buckets - 1;
        Grow(ref _start, buckets + 1);
        _start[buckets] = _count;
        if (_count < ItemsForJobs)
        {
            _occupied = FindBuckets(0, _count, default);
            Sort(0, buckets, 0, _count, _given, _givenIds, _givenBuckets);
            return;
        }

        Grow(ref _parted, _count);
        Grow(ref _partedIds, _count);
        Grow(ref _partedBuckets, _count);
        _partShift = BitOperations.Log2((uint)buckets) - BitOperations.Log2(Parts);
        var blocks = (_count + ItemsPerBlock - 1) / ItemsPerBlock;
        Grow(ref _blockParts, blocks * Parts);
        Grow(ref _blockCells, blocks);
        var jobs = scheduler ?? Jobs.Shared;
        jobs.Schedule(blocks, _countJob, default, NearbyMarkers.Job).Complete();

        // Where each block's items of each part go: the parts in order, and in each the blocks in order.
        var next = 0;
        for (var part = 0; part < Parts; part++)
        {
            _partStart[part] = next;
            for (var at = part; at < blocks * Parts; at += Parts)
                (_blockParts[at], next) = (next, next + _blockParts[at]);
        }

        _partStart[Parts] = next;
        _occupied = Cells.None;
        foreach (ref readonly var cells in _blockCells.AsSpan(0, blocks))
            _occupied = _occupied.With(cells.MinX, cells.MinY, cells.MinZ).With(cells.MaxX, cells.MaxY, cells.MaxZ);
        var parted = jobs.Schedule(blocks, _partJob, default, NearbyMarkers.Job);
        jobs.Schedule(Parts, _sortJob, parted, NearbyMarkers.Job).Complete();
    }

    /// <summary>What is within <paramref name="radius"/> of <paramref name="center"/>, the edge included.</summary>
    public Hits InRadius(Vector3 center, float radius, uint mask) =>
        new(this, center, center - new Vector3(radius), center + new Vector3(radius), radius >= 0f ? radius * radius : -1f, mask);

    /// <summary>What is in a box, its faces included.</summary>
    public Hits InBox(Vector3 min, Vector3 max, uint mask) => new(this, (min + max) * 0.5f, min, max, float.PositiveInfinity, mask);

    /// <summary>
    /// The nearest items, nearest first and by id where two are as near: as many as <paramref name="hits"/> has room for, at most the square root of
    /// <paramref name="rangeSquared"/> away. Returns how many there are.
    /// </summary>
    public int Nearest<TFilter>(Vector3 center, float rangeSquared, uint mask, TFilter filter, Span<SpatialHit> hits)
        where TFilter : struct, ISpatialFilter
    {
        if (hits.Length == 0 || _count == 0 || !(rangeSquared >= 0f))
            return 0;
        var search = new Search<TFilter>(center, rangeSquared, mask, filter, hits);
        var range = MathF.Sqrt(rangeSquared);
        var box = CellsOf(center - new Vector3(range), center + new Vector3(range));
        if (box.IsEmpty)
            return 0;
        int cx = CellOf(center.X), cy = CellOf(center.Y), cz = CellOf(center.Z);

        // Rings of cells outwards, until the next is farther away than the search still goes.
        long left = Math.Max(_count, 16); // cells to look at: with more of them than items, most are empty and looking at every item is faster
        for (var ring = 0; left > 0; ring++, left--)
        {
            if (ring > 0)
            {
                var gap = DistanceToRing(center, cx, cy, cz, ring);
                if (gap > 0f && gap * gap > search.RangeSquared)
                    return search.Found;
            }

            var (minX, maxX) = (cx - ring, cx + ring);
            if (minX < box.MinX && maxX > box.MaxX && cy - ring < box.MinY && cy + ring > box.MaxY && cz - ring < box.MinZ && cz + ring > box.MaxZ)
                return search.Found;
            for (var z = Math.Max(cz - ring, box.MinZ); z <= Math.Min(cz + ring, box.MaxZ) && left > 0; z++)
            {
                for (var y = Math.Max(cy - ring, box.MinY); y <= Math.Min(cy + ring, box.MaxY) && left > 0; y++)
                {
                    var row = RowOf(y, z);
                    if (Math.Abs(z - cz) == ring || Math.Abs(y - cy) == ring)
                    {
                        int from = Math.Max(minX, box.MinX), to = Math.Min(maxX, box.MaxX);
                        left -= Math.Max(0L, to - (long)from + 1);
                        if (from <= to && left > 0) // then the row has fewer cells than there are buckets
                            Visit(ref search, row, from, to, y, z);
                        continue;
                    }

                    left -= 2;
                    if (minX >= box.MinX && minX <= box.MaxX)
                        Visit(ref search, row, minX, minX, y, z);
                    if (maxX <= box.MaxX && maxX >= box.MinX)
                        Visit(ref search, row, maxX, maxX, y, z);
                }
            }
        }

        search.Restart(rangeSquared);
        for (var i = 0; i < _count; i++)
            search.Consider(_items[i], _ids[i]);
        return search.Found;
    }

    private void Visit<TFilter>(ref Search<TFilter> search, uint row, int minX, int maxX, int y, int z)
        where TFilter : struct, ISpatialFilter
    {
        var first = (int)(row + (uint)minX) & _mask;
        var last = first + (maxX - minX);
        VisitRun(ref search, _start[first], _start[Math.Min(last, _mask) + 1], y, z);
        if (last > _mask)
            VisitRun(ref search, 0, _start[(last & _mask) + 1], y, z);
    }

    private void VisitRun<TFilter>(ref Search<TFilter> search, int at, int end, int y, int z)
        where TFilter : struct, ISpatialFilter
    {
        for (; at < end; at++)
        {
            ref readonly var item = ref _items[at];
            if (search.IsNear(item) && CellOf(item.Position.Y) == y && CellOf(item.Position.Z) == z) // not one of another row in the same bucket
                search.Consider(item, _ids[at]);
        }
    }

    // From the point to the closest cell of a ring around its own.
    private float DistanceToRing(Vector3 center, int cx, int cy, int cz, int ring)
    {
        var gap = MathF.Min(center.X - ((cx - ring + 1f) * _cellSize), ((cx + (float)ring) * _cellSize) - center.X);
        gap = MathF.Min(gap, MathF.Min(center.Y - ((cy - ring + 1f) * _cellSize), ((cy + (float)ring) * _cellSize) - center.Y));
        gap = MathF.Min(gap, MathF.Min(center.Z - ((cz - ring + 1f) * _cellSize), ((cz + (float)ring) * _cellSize) - center.Z));
        var size = MathF.Max(MathF.Abs(center.X), MathF.Max(MathF.Abs(center.Y), MathF.Abs(center.Z)));
        return gap - ((size + _cellSize) * 1e-6f); // rounding never leaves an item out
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int CellOf(float v)
    {
        var cell = MathF.Floor(v * _perCell);
        return cell < -MaxCell ? (int)-MaxCell : cell > MaxCell ? (int)MaxCell : (int)cell;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RowOf(int y, int z)
    {
        var row = ((uint)y * 0x9E3779B1u) ^ ((uint)z * 0x85EBCA77u);
        return row ^ (row >> 15);
    }

    // The cells of a box that can have items. The box is a little larger, so that rounding never leaves one out.
    private Cells CellsOf(Vector3 min, Vector3 max)
    {
        var edge = (Vector3.Max(Vector3.Abs(min), Vector3.Abs(max)) + new Vector3(_cellSize)) * 1e-6f;
        (min, max) = (min - edge, max + edge);
        return new Cells(
            Math.Max(CellOf(min.X), _occupied.MinX), Math.Max(CellOf(min.Y), _occupied.MinY), Math.Max(CellOf(min.Z), _occupied.MinZ),
            Math.Min(CellOf(max.X), _occupied.MaxX), Math.Min(CellOf(max.Y), _occupied.MaxY), Math.Min(CellOf(max.Z), _occupied.MaxZ));
    }

    private Cells FindBuckets(int from, int to, Span<int> parts)
    {
        var cells = Cells.None;
        for (var i = from; i < to; i++)
        {
            var position = _given[i].Position;
            int x = CellOf(position.X), y = CellOf(position.Y), z = CellOf(position.Z);
            cells = cells.With(x, y, z);
            var bucket = (int)(RowOf(y, z) + (uint)x) & _mask;
            _givenBuckets[i] = bucket;
            if (parts.Length > 0)
                parts[bucket >> _partShift]++;
        }

        return cells;
    }

    // A stable counting sort of the items from..to, which are those of the buckets first..end.
    private void Sort(int first, int end, int from, int to, SpatialItem[] items, ulong[] ids, int[] buckets)
    {
        var start = _start;
        start.AsSpan(first, end - first).Clear();
        for (var i = from; i < to; i++)
            start[buckets[i]]++;
        var next = from;
        for (var bucket = first; bucket < end; bucket++)
            start[bucket] = next += start[bucket]; // where it ends, for now
        for (var i = to - 1; i >= from; i--)
        {
            var at = --start[buckets[i]];
            _items[at] = items[i];
            _ids[at] = ids[i];
        }
    }

    private static void Grow<T>([NotNull] ref T[]? array, int needed)
    {
        if (array is null || array.Length < needed)
            array = new T[Math.Max(needed, (array?.Length ?? 0) * 2)];
    }

    private readonly record struct Cells(int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ)
    {
        public static Cells None => new(int.MaxValue, int.MaxValue, int.MaxValue, int.MinValue, int.MinValue, int.MinValue);

        public bool IsEmpty => MinX > MaxX || MinY > MaxY || MinZ > MaxZ;

        public Cells With(int x, int y, int z) =>
            new(Math.Min(MinX, x), Math.Min(MinY, y), Math.Min(MinZ, z), Math.Max(MaxX, x), Math.Max(MaxY, y), Math.Max(MaxZ, z));
    }

    private sealed class CountJob(SpatialGrid grid) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            var parts = grid._blockParts.AsSpan(chunk * Parts, Parts);
            parts.Clear();
            grid._blockCells[chunk] = grid.FindBuckets(chunk * ItemsPerBlock, Math.Min(grid._count, (chunk + 1) * ItemsPerBlock), parts);
        }
    }

    private sealed class PartJob(SpatialGrid grid) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            Span<int> next = stackalloc int[Parts]; // of its own: the blocks' counts share cache lines
            grid._blockParts.AsSpan(chunk * Parts, Parts).CopyTo(next);
            var end = Math.Min(grid._count, (chunk + 1) * ItemsPerBlock);
            for (var i = chunk * ItemsPerBlock; i < end; i++)
            {
                var bucket = grid._givenBuckets[i];
                var at = next[bucket >> grid._partShift]++;
                grid._parted[at] = grid._given[i];
                grid._partedIds[at] = grid._givenIds[i];
                grid._partedBuckets[at] = bucket;
            }
        }
    }

    private sealed class SortJob(SpatialGrid grid) : IJobChunk
    {
        public void Execute(int chunk, int thread) => grid.Sort(chunk << grid._partShift, (chunk + 1) << grid._partShift,
            grid._partStart[chunk], grid._partStart[chunk + 1], grid._parted, grid._partedIds, grid._partedBuckets);
    }

    private ref struct Search<TFilter>(Vector3 center, float rangeSquared, uint mask, TFilter filter, Span<SpatialHit> hits)
        where TFilter : struct, ISpatialFilter
    {
        private readonly Span<SpatialHit> _hits = hits;
        private TFilter _filter = filter;

        /// <summary>What is farther away is not looked at: the range, then the distance of the farthest that is kept.</summary>
        public float RangeSquared = rangeSquared;

        public int Found;

        public void Restart(float rangeSquared) => (RangeSquared, Found) = (rangeSquared, 0);

        public readonly bool IsNear(in SpatialItem item) => DistanceSquared(item.Position, center) <= RangeSquared && (item.Layers & mask) != 0;

        public void Consider(in SpatialItem item, ulong id)
        {
            var distance = DistanceSquared(item.Position, center);
            if (!(distance <= RangeSquared) || (item.Layers & mask) == 0 || !_filter.Takes(id))
                return;
            var i = Found;
            if (Found == _hits.Length)
            {
                if (!Before(distance, id, _hits[--i]))
                    return;
            }
            else
            {
                Found++;
            }

            for (; i > 0 && Before(distance, id, _hits[i - 1]); i--)
                _hits[i] = _hits[i - 1];
            _hits[i] = new SpatialHit { Id = id, Position = item.Position, DistanceSquared = distance };
            if (Found == _hits.Length)
                RangeSquared = _hits[^1].DistanceSquared;
        }

        private static bool Before(float distance, ulong id, in SpatialHit other) =>
            distance < other.DistanceSquared || (distance == other.DistanceSquared && id < other.Id);
    }

    // Not Vector3.DistanceSquared, which adds in another order on another processor.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DistanceSquared(Vector3 a, Vector3 b)
    {
        float x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return (x * x) + (y * y) + (z * z);
    }

    /// <summary>Walks what a query finds, in the order of the grid.</summary>
    public ref struct Hits
    {
        private readonly SpatialItem[] _items;
        private readonly SpatialGrid _grid;
        private readonly Vector3 _center, _min, _max;
        private readonly float _rangeSquared;
        private readonly bool _isBox;
        private readonly uint _mask;
        private readonly Cells _cells;
        private readonly bool _all; // more cells than items: goes through these instead
        private int _y, _z;
        private int _at;          // the item it is at
        private int _next, _end;  // the items of the row that are still to test
        private int _block;       // the first of those that were tested last
        private ulong _bits;      // which of them are in range and were not returned yet
        private int _wrapped; // how far the row goes on from the first bucket, in items

        internal Hits(SpatialGrid grid, Vector3 center, Vector3 min, Vector3 max, float rangeSquared, uint mask)
        {
            (_grid, _items) = (grid, grid._items);
            (_center, _min, _max, _rangeSquared, _mask) = (center, min, max, rangeSquared, mask);
            _isBox = float.IsPositiveInfinity(rangeSquared);
            _cells = grid.CellsOf(min, max);
            var (x, y, z) = (_cells.MaxX - (long)_cells.MinX + 1, _cells.MaxY - (long)_cells.MinY + 1, _cells.MaxZ - (long)_cells.MinZ + 1);
            if (grid._count == 0 || x <= 0 || y <= 0 || z <= 0)
            {
                (_y, _z) = (_cells.MaxY, _cells.MaxZ); // nothing
                return;
            }

            _all = x > grid._mask || (double)x * y * z > grid._count;
            if (_all)
            {
                (_end, _y, _z) = (grid._count, _cells.MaxY, _cells.MaxZ);
                return;
            }

            (_y, _z) = (_cells.MinY, _cells.MinZ);
            StartRow();
        }

        /// <summary>The next one; false after the last.</summary>
        public bool MoveNext()
        {
            while (true)
            {
                while (_bits != 0)
                {
                    _at = _block + BitOperations.TrailingZeroCount(_bits);
                    _bits &= _bits - 1;
                    ref readonly var position = ref _items[_at].Position;
                    if (_all || (_grid.CellOf(position.Y) == _y && _grid.CellOf(position.Z) == _z)) // not one of another row in the same bucket
                        return true;
                }

                if (_next < _end)
                {
                    TestBlock();
                    continue;
                }

                if (_wrapped > 0)
                {
                    (_next, _end, _wrapped) = (0, _wrapped, 0);
                    continue;
                }

                if (_y < _cells.MaxY)
                    _y++;
                else if (_z < _cells.MaxZ)
                    (_y, _z) = (_cells.MinY, _z + 1);
                else
                    return false;
                StartRow();
            }
        }

        // Which of the next 64 items are in range, without a branch for each: a processor guesses half of those wrong.
        private void TestBlock()
        {
            _block = _next;
            _next = Math.Min(_end, _next + 64);
            var items = _items.AsSpan(_block, _next - _block);
            var bits = 0ul;
            if (_isBox)
            {
                for (var i = 0; i < items.Length; i++)
                    bits |= (IsInBox(items[i].Position) & (items[i].Layers & _mask) != 0 ? 1ul : 0ul) << i;
            }
            else
            {
                var (center, range, mask) = (_center, _rangeSquared, _mask);
                for (var i = 0; i < items.Length; i++)
                    bits |= (DistanceSquared(items[i].Position, center) <= range & (items[i].Layers & mask) != 0 ? 1ul : 0ul) << i;
            }

            _bits = bits;
        }

        /// <summary>The one it is at.</summary>
        public readonly SpatialHit Current => new() { Id = _grid._ids[_at], Position = _items[_at].Position, DistanceSquared = DistanceSquared(_items[_at].Position, _center) };

        private void StartRow()
        {
            var first = (int)(RowOf(_y, _z) + (uint)_cells.MinX) & _grid._mask;
            var last = first + (_cells.MaxX - _cells.MinX);
            _next = _grid._start[first];
            _end = _grid._start[Math.Min(last, _grid._mask) + 1];
            _wrapped = last > _grid._mask ? _grid._start[(last & _grid._mask) + 1] : 0;
        }

        private readonly bool IsInBox(Vector3 p) =>
            p.X >= _min.X & p.Y >= _min.Y & p.Z >= _min.Z & p.X <= _max.X & p.Y <= _max.Y & p.Z <= _max.Z;
    }
}

internal static class NearbyMarkers
{
    public static readonly ProfilerMarker Build = new("Nearby entities", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
    public static readonly ProfilerMarker Job = new("Nearby entities job", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
}
