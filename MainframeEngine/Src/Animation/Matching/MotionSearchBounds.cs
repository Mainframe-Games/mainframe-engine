namespace MainframeEngine;

/// <summary>
/// Bounding boxes of a motion database's features over blocks of <see cref="SmallBlock"/> and <see cref="LargeBlock"/>
/// frames (G1g.4b; Holden, Learned Motion Matching, 2020): a block whose box is further from a query than the best frame so
/// far cannot hold a better one, so the search skips it. Consecutive frames of motion are close, so the boxes are tight.
/// Built once with the database (8 floats a frame).
/// </summary>
public sealed class MotionSearchBounds
{
    /// <summary>Frames in a small block.</summary>
    public const int SmallBlock = 16;

    /// <summary>Frames in a large block.</summary>
    public const int LargeBlock = 128;

    private readonly float[] _smallMin, _smallMax, _largeMin, _largeMax;

    /// <summary>The boxes of <paramref name="features"/> (<see cref="MotionFeatures.Count"/> per frame).</summary>
    public MotionSearchBounds(ReadOnlySpan<float> features)
    {
        const int n = MotionFeatures.Count;
        FrameCount = features.Length / n;
        (_smallMin, _smallMax) = Boxes(features, SmallBlock);
        (_largeMin, _largeMax) = Boxes(features, LargeBlock);
    }

    /// <summary>The frames the boxes cover.</summary>
    public int FrameCount { get; }

    /// <summary>The squared distance from <paramref name="query"/> to block <paramref name="block"/>'s box of <paramref name="size"/> frames: no frame in it is nearer.</summary>
    public float LowerBound(int size, int block, ReadOnlySpan<float> query)
    {
        const int n = MotionFeatures.Count;
        var (min, max) = size == SmallBlock ? (_smallMin, _smallMax) : (_largeMin, _largeMax);
        var lo = min.AsSpan(block * n, n);
        var hi = max.AsSpan(block * n, n);
        var cost = 0f;
        for (var i = 0; i < n; i++)
        {
            var q = query[i];
            var d = q < lo[i] ? lo[i] - q : q > hi[i] ? q - hi[i] : 0f;
            cost += d * d;
        }

        return cost;
    }

    private (float[] Min, float[] Max) Boxes(ReadOnlySpan<float> features, int size)
    {
        const int n = MotionFeatures.Count;
        var blocks = (FrameCount + size - 1) / size;
        var min = new float[blocks * n];
        var max = new float[blocks * n];
        Array.Fill(min, float.MaxValue);
        Array.Fill(max, float.MinValue);
        for (var f = 0; f < FrameCount; f++)
        {
            var b = f / size * n;
            for (var i = 0; i < n; i++)
            {
                var v = features[f * n + i];
                if (v < min[b + i])
                    min[b + i] = v;
                if (v > max[b + i])
                    max[b + i] = v;
            }
        }

        return (min, max);
    }
}
