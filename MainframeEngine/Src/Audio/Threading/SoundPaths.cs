using System.Numerics;

namespace MainframeEngine.Audio;

/// <summary>
/// The ways that sound takes from everywhere nearby around corners to the listener (ADR 0424). Space around the listener is a grid of cells; two neighbours are linked unless a surface crosses the
/// line between their middles, which leaves no hole in a wall, however thin or askew. From the listener's cell outwards, each cell gets the last corner on its shortest way: the
/// one before it on the way in a straight line (lazy Theta*, with the line of sight handed on from cell to cell).
/// </summary>
internal sealed class SoundPaths
{
    /// <summary>Side of a cell in metres. A gap that is wider lets sound through for certain.</summary>
    public const float Cell = 0.5f;

    private const int HalfWide = 64; // cells to each side, along X and Z
    private const int HalfHigh = 12;
    private const int Wide = 2 * HalfWide + 1;
    private const int High = 2 * HalfHigh + 1;
    private const int Count = Wide * Wide * High;
    private const int Up = Wide * Wide; // from a cell to the one above; 1 is along X, and Wide along Z
    private const int Middle = HalfHigh * Up + HalfWide * Wide + HalfWide;
    private const float MaxWay = 48f / Cell;
    private const float BucketsPerCell = 2f;
    private const int MaxCorners = 64;

    private const byte WallX = 1; // between a cell and the next one along the axis
    private const byte WallY = 2;
    private const byte WallZ = 4;
    private const byte Settled = 8;

    private readonly byte[] _cells = new byte[Count];
    private readonly int[] _from = new int[Count]; // the cell of the last corner; -1 where no way leads
    private readonly float[] _way;
    private readonly List<int>[] _queue;

    /// <param name="shared">What <see cref="Find"/> works with is each one's own; the rest is lent by this one.</param>
    public SoundPaths(SoundPaths? shared = null)
    {
        _way = shared?._way ?? new float[Count];
        _queue = shared?._queue ?? new List<int>[(int)(MaxWay * BucketsPerCell) + 8];
        for (var i = 0; i < _queue.Length; i++)
            _queue[i] ??= [];
    }

    /// <summary>Where the listener was, around the same point as the surfaces.</summary>
    public Vector3 Listener { get; private set; }

    /// <summary>Works everything out anew.</summary>
    /// <param name="corners">Of the surfaces, three for each triangle.</param>
    /// <param name="listener">Where the listener is.</param>
    public void Build(ReadOnlySpan<Vector3> corners, Vector3 listener)
    {
        Listener = listener;
        Array.Clear(_cells);
        Array.Fill(_from, -1);
        for (var i = 0; i + 2 < corners.Length; i += 3)
        {
            // From here on a cell is 1 long, and its middle is at whole numbers.
            var a = (corners[i] - listener) / Cell;
            var b = (corners[i + 1] - listener) / Cell;
            var c = (corners[i + 2] - listener) / Cell;
            Cross(new Vector3(a.Y, a.Z, a.X), new Vector3(b.Y, b.Z, b.X), new Vector3(c.Y, c.Z, c.X), HalfHigh, HalfWide, HalfWide, Up, Wide, 1, WallX);
            Cross(new Vector3(a.X, a.Z, a.Y), new Vector3(b.X, b.Z, b.Y), new Vector3(c.X, c.Z, c.Y), HalfWide, HalfWide, HalfHigh, 1, Wide, Up, WallY);
            Cross(a, b, c, HalfWide, HalfHigh, HalfWide, 1, Up, Wide, WallZ);
        }

        Flood();
    }

    /// <summary>The way from a place to the listener.</summary>
    /// <param name="place">Around the same point as the surfaces.</param>
    /// <param name="corner">What the listener hears it from: the first corner on the way there.</param>
    /// <param name="length">Of the way, in metres.</param>
    /// <param name="turn">How far it turns on it, in radians.</param>
    /// <returns>False when there is none, or it is too long.</returns>
    public bool Find(Vector3 place, out Vector3 corner, out float length, out float turn)
    {
        (corner, length, turn) = (place, 0f, 0f);
        var at = (place - Listener) / Cell;
        if (!(MathF.Abs(at.X) < HalfWide && MathF.Abs(at.Y) < HalfHigh && MathF.Abs(at.Z) < HalfWide))
            return false;
        var cell = IndexOf((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
        if (_from[cell] < 0)
            return false;

        // From the listener, each time on to the farthest corner in sight, as cells turn where air does not.
        Span<int> corners = stackalloc int[MaxCorners];
        var count = 0;
        for (var i = cell; i != Middle; i = _from[i])
        {
            if (count == MaxCorners)
                return false;
            corners[count++] = i;
        }

        var last = Vector3.Zero;
        var way = Vector3.Zero;
        var here = Middle;
        while (count > 0)
        {
            var next = count - 1;
            for (var i = 0; i < next; i++)
            {
                if (Sees(here, corners[i]))
                    next = i;
            }

            var to = next == 0 ? at : PlaceOf(corners[next]);
            var on = to - last;
            if (here == Middle)
                corner = Listener + to * Cell;
            else if (way.LengthSquared() > 0f && on.LengthSquared() > 0f)
                turn += MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize(on)), -1f, 1f));
            length += on.Length() * Cell;
            (last, way, here, count) = (to, on, corners[next], next);
        }

        return true;
    }

    private static int IndexOf(int x, int y, int z) => (y + HalfHigh) * Up + (z + HalfWide) * Wide + x + HalfWide;

    private static Vector3 PlaceOf(int cell) => new(cell % Wide - HalfWide, cell / Up - HalfHigh, cell / Wide % Wide - HalfWide);

    // The lines between middles run along Z of what is given; U and V are the other two. Lines through an edge count for both of its triangles.
    private void Cross(Vector3 a, Vector3 b, Vector3 c, int halfU, int halfV, int halfW, int stepU, int stepV, int stepW, byte wall)
    {
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (!(MathF.Abs(area) > 1e-7f)) // along the lines
            return;
        var min = Vector3.Max(Vector3.Min(a, Vector3.Min(b, c)), new Vector3(-halfU, -halfV, -halfW));
        var max = Vector3.Min(Vector3.Max(a, Vector3.Max(b, c)), new Vector3(halfU, halfV, halfW));
        if (min.Z > max.Z)
            return;
        const float edge = -1e-5f;
        for (var v = (int)MathF.Ceiling(min.Y - 1e-4f); v <= max.Y + 1e-4f; v++)
        {
            for (var u = (int)MathF.Ceiling(min.X - 1e-4f); u <= max.X + 1e-4f; u++)
            {
                var forB = ((u - a.X) * (c.Y - a.Y) - (v - a.Y) * (c.X - a.X)) / area;
                var forC = ((b.X - a.X) * (v - a.Y) - (b.Y - a.Y) * (u - a.X)) / area;
                if (forB < edge || forC < edge || forB + forC > 1f - edge)
                    continue;
                var w = (int)MathF.Floor(a.Z + forB * (b.Z - a.Z) + forC * (c.Z - a.Z));
                if (w < -halfW || w >= halfW || u < -halfU || u > halfU || v < -halfV || v > halfV)
                    continue;
                _cells[Middle + u * stepU + v * stepV + w * stepW] |= wall;
            }
        }
    }

    private void Flood()
    {
        Array.Fill(_way, float.PositiveInfinity);
        foreach (var bucket in _queue)
            bucket.Clear();
        _way[Middle] = 0f;
        _from[Middle] = Middle;
        _queue[0].Add(Middle);
        for (var at = 0; at < _queue.Length; at++)
        {
            for (var i = 0; i < _queue[at].Count; i++) // it may get more
                Settle(_queue[at][i], at);
        }

        for (var i = 0; i < Count; i++)
        {
            if ((_cells[i] & Settled) == 0)
                _from[i] = -1; // it was only offered a way
        }
    }

    private void Settle(int cell, int bucket)
    {
        if ((_cells[cell] & Settled) != 0)
            return;
        var from = _from[cell];
        if (cell != Middle && !IsInSight(cell, from))
        {
            // The neighbour with the shortest way is the corner.
            var shortest = float.PositiveInfinity;
            for (var side = 0; side < 6; side++)
            {
                if (Beside(cell, side) is var other && other >= 0 && (_cells[other] & Settled) != 0 && _way[other] + 1f < shortest)
                    (shortest, from) = (_way[other] + 1f, other);
            }

            (_way[cell], _from[cell]) = (shortest, from);
            if (Queue(shortest) > bucket)
            {
                Offer(cell);
                _way[cell] = MathF.BitIncrement(shortest); // others may still have a shorter one to offer
                return;
            }
        }

        _cells[cell] |= Settled;
        var origin = PlaceOf(from);
        for (var side = 0; side < 6; side++)
        {
            var other = Beside(cell, side);
            if (other < 0 || (_cells[other] & Settled) != 0)
                continue;
            var way = _way[from] + Vector3.Distance(PlaceOf(other), origin);
            if (way < _way[other] && way < MaxWay)
            {
                (_way[other], _from[other]) = (way, from);
                Offer(other);
            }
        }
    }

    private static int Queue(float way) => (int)(way * BucketsPerCell);

    private void Offer(int cell)
    {
        var bucket = Queue(_way[cell]);
        if (bucket < _queue.Length)
            _queue[bucket].Add(cell);
    }

    // The cell before it on the straight line saw the corner, and it sees that cell.
    private bool IsInSight(int cell, int corner)
    {
        var before = Before(cell, corner);
        return before == corner ? Touches(cell, corner) : (_cells[before] & Settled) != 0 && _from[before] == corner && Touches(cell, before);
    }

    private bool Sees(int from, int to)
    {
        while (to != from)
        {
            var before = Before(to, from);
            if (!Touches(to, before))
                return false;
            to = before;
        }

        return true;
    }

    // One step along the longest side of the way there.
    private static int Before(int cell, int target)
    {
        var way = PlaceOf(target) - PlaceOf(cell);
        var longest = MathF.Max(MathF.Abs(way.X), MathF.Max(MathF.Abs(way.Y), MathF.Abs(way.Z)));
        var step = way / longest;
        return cell + (int)MathF.Round(step.X) + (int)MathF.Round(step.Y) * Up + (int)MathF.Round(step.Z) * Wide;
    }

    // Whether one can go from a cell to one beside it, also across an edge or a corner: along the axes in one order or the other.
    private bool Touches(int cell, int other)
    {
        var (a, b) = (PlaceOf(cell), PlaceOf(other));
        var x = (int)(b.X - a.X);
        var y = (int)(b.Y - a.Y) * Up;
        var z = (int)(b.Z - a.Z) * Wide;
        return Walk(cell, x, z, y) || Walk(cell, z, x, y) || Walk(cell, y, x, z) || Walk(cell, y, z, x);
    }

    private bool Walk(int cell, int first, int second, int third) =>
        IsOpen(cell, first) && IsOpen(cell + first, second) && IsOpen(cell + first + second, third);

    private bool IsOpen(int cell, int step) => step switch
    {
        0 => true,
        1 => (_cells[cell] & WallX) == 0,
        -1 => (_cells[cell - 1] & WallX) == 0,
        Wide => (_cells[cell] & WallZ) == 0,
        -Wide => (_cells[cell - Wide] & WallZ) == 0,
        Up => (_cells[cell] & WallY) == 0,
        _ => (_cells[cell - Up] & WallY) == 0,
    };

    // The neighbour on a side that one can go to; -1 without.
    private int Beside(int cell, int side)
    {
        var (step, along, size) = side switch
        {
            0 => (1, cell % Wide, Wide),
            1 => (-1, cell % Wide, Wide),
            2 => (Wide, cell / Wide % Wide, Wide),
            3 => (-Wide, cell / Wide % Wide, Wide),
            4 => (Up, cell / Up, High),
            _ => (-Up, cell / Up, High),
        };
        return (step > 0 ? along + 1 < size : along > 0) && IsOpen(cell, step) ? cell + step : -1;
    }
}
