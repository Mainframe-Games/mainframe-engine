using System.Runtime.CompilerServices;

namespace MainframeEngine;

/// <summary>
/// Where the water of a height field goes. From the outlets (the low points of the edge, and the sea) it floods the land from below, always at the lowest place, so that every other point gets
/// one to drain to, also out of a hollow. That gives an order in which each point comes after the one it drains to.
/// </summary>
internal sealed class TerrainDrainage
{
    private readonly int _side;
    private readonly ulong[] _heap;
    private int _count;

    public TerrainDrainage(int side)
    {
        _side = side;
        var points = side * side;
        _heap = new ulong[points + 1];
        (Order, Receiver, Filled, Area) = (new int[points], new int[points], new float[points], new float[points]);
    }

    /// <summary>All points, each after the one it drains to.</summary>
    public int[] Order { get; }

    /// <summary>The point that each one drains to; an outlet has itself.</summary>
    public int[] Receiver { get; }

    /// <summary>The surface with its hollows filled just enough for the water to run out.</summary>
    public float[] Filled { get; }

    /// <summary>How much land drains through each point, its own included, in points.</summary>
    public float[] Area { get; }

    /// <summary>Works everything out for <paramref name="heights"/>.</summary>
    /// <param name="heights">The height field.</param>
    /// <param name="sea">Points at this height or below are outlets.</param>
    /// <param name="cancel">Stops it.</param>
    /// <param name="seed">With one, water does not always take the steepest of the eight ways, only more often: over many rounds that hides the grid.</param>
    public void Flood(float[] heights, float sea, CancellationToken cancel, uint seed = 0)
    {
        const int waiting = -2, unseen = -1;
        var side = _side;
        Array.Fill(Receiver, unseen);
        _count = 0;
        for (var i = 0; i < heights.Length; i++)
        {
            if (heights[i] > sea && !IsLowPointOfTheEdge(heights, i))
                continue;
            Filled[i] = heights[i];
            Receiver[i] = waiting;
            Push(heights[i], i);
        }

        var done = 0;
        Span<int> around = [-1, 1, -side, side, -side - 1, -side + 1, side - 1, side + 1];
        while (_count > 0)
        {
            if ((done & 0xFFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            var i = Pop();
            Order[done++] = i;
            var (x, z) = (i % side, i / side);
            var level = Filled[i];
            // A filled hollow still slopes a little towards its way out, and here more than there, so that the way through it winds.
            var next = level + 2e-4f;
            if (seed != 0 && heights[i] < level)
            {
                var slow = 0.5f + 0.5f * TerrainMaths.Noise(x * (1f / 9f), z * (1f / 9f), seed) + 0.5f * TerrainMaths.Noise(x * (1f / 23f), z * (1f / 23f), seed + 1u);
                next = level + 2e-4f + 4e-3f * Math.Max(slow, 0f);
            }

            var (best, steepest) = (i, 0f);
            for (var n = 0; n < 8; n++)
            {
                var (dx, dz) = (n is 0 or 4 or 6 ? -1 : n is 1 or 5 or 7 ? 1 : 0, n is 2 or 4 or 5 ? -1 : n is 3 or 6 or 7 ? 1 : 0);
                if ((uint)(x + dx) >= (uint)side || (uint)(z + dz) >= (uint)side)
                    continue;
                var j = i + around[n];
                if (Receiver[j] == unseen)
                {
                    Receiver[j] = waiting;
                    Filled[j] = Math.Max(heights[j], next);
                    Push(Filled[j], j);
                }
                else if (Receiver[j] != waiting && Filled[j] < level)
                {
                    var slope = (level - Filled[j]) * (n < 4 ? 1f : 0.70710678f);
                    if (seed != 0)
                        slope *= 0.4f + (TerrainMaths.Hash(i, n, seed) & 0xFFFF) * (0.6f / 65536f);
                    if (slope > steepest)
                        (best, steepest) = (j, slope);
                }
            }

            Receiver[i] = best;
        }

        Array.Fill(Area, 1f);
        for (var n = Order.Length - 1; n >= 0; n--)
        {
            var i = Order[n];
            if (Receiver[i] != i)
                Area[Receiver[i]] += Area[i];
        }
    }

    /// <summary>Cuts a way out of every hollow, along the way that the water found.</summary>
    /// <param name="heights">What the flood was worked out for.</param>
    /// <param name="deepest">Hollows deeper than this stay.</param>
    public void Breach(float[] heights, float deepest = float.PositiveInfinity)
    {
        for (var n = Order.Length - 1; n >= 0; n--)
        {
            var i = Order[n];
            var to = Receiver[i];
            if (heights[to] > heights[i] && Filled[i] - heights[i] <= deepest)
                heights[to] = heights[i];
        }
    }

    // The rest of the edge drains like any land: as an outlet it would stay standing as a wall while the ground behind it is cut down. Of equal heights the first point counts as the
    // lower, so there is always an outlet.
    private bool IsLowPointOfTheEdge(float[] heights, int i)
    {
        var side = _side;
        var (x, z) = (i % side, i / side);
        var (acrossX, acrossZ) = (z == 0 || z == side - 1, x == 0 || x == side - 1);
        if (!acrossX && !acrossZ)
            return false;
        return (!acrossX || ((x == 0 || Below(i - 1)) && (x == side - 1 || Below(i + 1)))) &&
               (!acrossZ || ((z == 0 || Below(i - side)) && (z == side - 1 || Below(i + side))));

        bool Below(int other) => heights[i] < heights[other] || (heights[i] == heights[other] && i < other);
    }

    // A heap of (height, point) in one number: equal heights go by the point, so the order is the same everywhere.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Push(float height, int point)
    {
        var bits = BitConverter.SingleToUInt32Bits(height + 0f); // -0 becomes 0
        bits = (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
        var key = (ulong)bits << 32 | (uint)point;
        var at = _count++;
        while (at > 0)
        {
            var parent = (at - 1) >> 2;
            if (_heap[parent] <= key)
                break;
            _heap[at] = _heap[parent];
            at = parent;
        }

        _heap[at] = key;
    }

    private int Pop()
    {
        var top = _heap[0];
        var key = _heap[--_count];
        var at = 0;
        while (true)
        {
            var first = at * 4 + 1;
            if (first >= _count)
                break;
            var least = first;
            var last = Math.Min(first + 4, _count);
            for (var child = first + 1; child < last; child++)
                if (_heap[child] < _heap[least])
                    least = child;
            if (_heap[least] >= key)
                break;
            _heap[at] = _heap[least];
            at = least;
        }

        _heap[at] = key;
        return (int)(uint)top;
    }
}
