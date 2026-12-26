using System.Numerics;

namespace MainframeEngine;

/// <summary>The water of a <see cref="SurfWater"/> as the GPU last told it (report.comp.slang): some of the cells, a few frames old.</summary>
internal sealed class SurfReport
{
    private const int MostEntries = 128;

    // Metres. Less than this only wets the ground.
    private const float Film = 0.004f;

    private readonly float _cellSize;
    private readonly float _size;

    // The one that is written is not the one that is read, for systems on other threads may ask while a new one comes in.
    private Vector4[] _latest;
    private Vector4[] _other;
    private volatile bool _there;

    public SurfReport(int cells, float cellSize)
    {
        (_cellSize, _size) = (cellSize, cells * cellSize);
        Stride = (cells + MostEntries - 1) / MostEntries;
        Side = cells / Stride;
        (_latest, _other) = (new Vector4[Count], new Vector4[Count]);
    }

    /// <summary>Cells from one entry to the next.</summary>
    public int Stride { get; }

    /// <summary>Entries along a side.</summary>
    public int Side { get; }

    /// <summary>All entries, after one that says how many cells the square had moved.</summary>
    public int Count => Side * Side + 1;

    /// <summary>False until the first has arrived.</summary>
    public bool IsThere => _there;

    public void Take(ReadOnlySpan<Vector4> report)
    {
        report.CopyTo(_other);
        _other = Interlocked.Exchange(ref _latest, _other);
        _there = true;
    }

    /// <summary>What it says is of another time.</summary>
    public void Forget() => _there = false;

    /// <summary>The water at a place.</summary>
    /// <param name="place">Metres from the entity along the axes of the square.</param>
    /// <param name="water">The height above the still sea, the depth, 0 where it is dry, and the flow along the axes.</param>
    /// <returns>Metres from the nearest side of the square; below 0 outside, where there is no answer.</returns>
    public float Sample(Vector2 place, out Vector4 water)
    {
        water = default;
        if (!_there)
            return -1f;
        var report = Volatile.Read(ref _latest);
        place -= new Vector2(report[0].X, report[0].Y) * _cellSize;
        var inside = _size / 2f - MathF.Max(MathF.Abs(place.X), MathF.Abs(place.Y));
        if (!(inside >= 0f))
            return -1f;

        // An entry is of the cell in the middle of those that it stands for.
        var at = (place + new Vector2(_size / 2f)) / _cellSize - new Vector2(Stride / 2 + 0.5f);
        at = Vector2.Clamp(at / Stride, Vector2.Zero, new Vector2(Side - 1));
        var (x, z) = (Math.Min((int)at.X, Side - 2), Math.Min((int)at.Y, Side - 2));
        var (right, down) = (at.X - x, at.Y - z);
        var first = 1 + z * Side + x;
        var all = Vector4.Lerp(Vector4.Lerp(report[first], report[first + 1], right), Vector4.Lerp(report[first + Side], report[first + Side + 1], right), down);
        water = all.Y > Film ? all : new Vector4(all.X, 0f, 0f, 0f);
        return inside;
    }
}
