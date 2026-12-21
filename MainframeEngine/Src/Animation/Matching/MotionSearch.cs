using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace MainframeEngine;

/// <summary>
/// The motion matching search (G1g.4b): the frame whose normalised features are nearest a query (squared distance), by
/// brute force over the frames: 128-bit SIMD where the CPU has it (SSE on x64, NEON on arm64), scalar otherwise. A frame is
/// dropped as soon as its trajectory part alone costs more than the best so far. Pure arrays, no nodes, 0 B: safe on the
/// job workers.
/// </summary>
public static class MotionSearch
{
    /// <summary>
    /// The frame of <c>[first, first + count)</c> nearest <paramref name="query"/> if it costs less than
    /// <paramref name="best"/> (then <paramref name="best"/> becomes its cost), else −1. Call it once per range with the same
    /// <paramref name="best"/> to search several.
    /// </summary>
    /// <param name="features">Every frame's features, <see cref="MotionFeatures.Count"/> per frame.</param>
    /// <param name="query">The normalised query, <see cref="MotionFeatures.Count"/> floats.</param>
    /// <param name="simd">False forces the scalar path (tests compare the two).</param>
    public static int Best(ReadOnlySpan<float> features, ReadOnlySpan<float> query, int first, int count, ref float best, bool simd = true)
    {
        const int n = MotionFeatures.Count;
        if (query.Length < n)
            throw new ArgumentException($"The query needs {n} floats.", nameof(query));
        if (first < 0 || count < 0 || (long)(first + count) * n > features.Length)
            throw new ArgumentOutOfRangeException(nameof(count), $"Frames {first}..{first + count} are outside the {features.Length / n} frames.");
        return simd && Vector128.IsHardwareAccelerated ? BestSimd(features, query, first, count, ref best) : BestScalar(features, query, first, count, ref best);
    }

    /// <summary>
    /// <see cref="Best(ReadOnlySpan{float}, ReadOnlySpan{float}, int, int, ref float, bool)"/>, skipping whole blocks of
    /// frames whose bounding boxes (<paramref name="bounds"/>, built over the same features) are already further from the
    /// query than the best so far (Holden's acceleration, 2020). Finds the same frame as the brute force.
    /// </summary>
    public static int Best(ReadOnlySpan<float> features, MotionSearchBounds bounds, ReadOnlySpan<float> query, int first, int count, ref float best)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        const int n = MotionFeatures.Count;
        if (first < 0 || count < 0 || (long)(first + count) * n > features.Length)
            throw new ArgumentOutOfRangeException(nameof(count), $"Frames {first}..{first + count} are outside the {features.Length / n} frames.");
        if (bounds.FrameCount * n != features.Length)
            throw new ArgumentException("The bounds were built over other features.", nameof(bounds));
        const int small = MotionSearchBounds.SmallBlock, large = MotionSearchBounds.LargeBlock;
        var end = first + count;
        var found = -1;
        var frame = first;
        while (frame < end)
        {
            if (frame % large == 0 && frame + large <= end && bounds.LowerBound(large, frame / large, query) >= best)
            {
                frame += large;
                continue;
            }

            var next = Math.Min((frame / small + 1) * small, end);
            if (frame % small != 0 || next - frame < small || bounds.LowerBound(small, frame / small, query) < best)
            {
                var candidate = Best(features, query, frame, next - frame, ref best);
                if (candidate >= 0)
                    found = candidate;
            }

            frame = next;
        }

        return found;
    }

    /// <summary>The squared distance between a frame's features and the query.</summary>
    public static float Cost(ReadOnlySpan<float> frameFeatures, ReadOnlySpan<float> query)
    {
        var cost = 0f;
        for (var i = 0; i < MotionFeatures.Count; i++)
        {
            var d = frameFeatures[i] - query[i];
            cost += d * d;
        }

        return cost;
    }

    private static int BestScalar(ReadOnlySpan<float> features, ReadOnlySpan<float> query, int first, int count, ref float best)
    {
        const int n = MotionFeatures.Count;
        var found = -1;
        for (var frame = first; frame < first + count; frame++)
        {
            var f = features.Slice(frame * n, n);
            var cost = 0f;
            for (var i = 0; i < 12; i++)
            {
                var d = f[i] - query[i];
                cost += d * d;
            }

            if (cost >= best)
                continue;
            for (var i = 12; i < n; i++)
            {
                var d = f[i] - query[i];
                cost += d * d;
            }

            if (cost < best)
            {
                best = cost;
                found = frame;
            }
        }

        return found;
    }

    // 27 floats: six 4-wide chunks and three scalars. The first three chunks are the trajectory (positions and facings).
    private static int BestSimd(ReadOnlySpan<float> features, ReadOnlySpan<float> query, int first, int count, ref float best)
    {
        const int n = MotionFeatures.Count;
        ref var q = ref MemoryMarshal.GetReference(query);
        var q0 = Vector128.LoadUnsafe(ref q);
        var q1 = Vector128.LoadUnsafe(ref q, 4);
        var q2 = Vector128.LoadUnsafe(ref q, 8);
        var q3 = Vector128.LoadUnsafe(ref q, 12);
        var q4 = Vector128.LoadUnsafe(ref q, 16);
        var q5 = Vector128.LoadUnsafe(ref q, 20);
        float q24 = query[24], q25 = query[25], q26 = query[26];
        ref var start = ref MemoryMarshal.GetReference(features);
        var found = -1;
        var bestCost = best;
        for (var frame = first; frame < first + count; frame++)
        {
            ref var f = ref Unsafe.Add(ref start, frame * n);
            var d = Vector128.LoadUnsafe(ref f) - q0;
            var sum = d * d;
            d = Vector128.LoadUnsafe(ref f, 4) - q1;
            sum += d * d;
            d = Vector128.LoadUnsafe(ref f, 8) - q2;
            sum += d * d;
            if (Vector128.Sum(sum) >= bestCost)
                continue;
            d = Vector128.LoadUnsafe(ref f, 12) - q3;
            sum += d * d;
            d = Vector128.LoadUnsafe(ref f, 16) - q4;
            sum += d * d;
            d = Vector128.LoadUnsafe(ref f, 20) - q5;
            sum += d * d;
            float a = Unsafe.Add(ref f, 24) - q24, b = Unsafe.Add(ref f, 25) - q25, c = Unsafe.Add(ref f, 26) - q26;
            var cost = Vector128.Sum(sum) + a * a + b * b + c * c;
            if (cost < bestCost)
            {
                bestCost = cost;
                found = frame;
            }
        }

        best = bestCost;
        return found;
    }
}
