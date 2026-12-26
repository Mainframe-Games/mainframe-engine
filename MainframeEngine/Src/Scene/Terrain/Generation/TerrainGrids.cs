namespace MainframeEngine;

/// <summary>Height fields of other sizes over the same land.</summary>
internal static class TerrainGrids
{
    /// <summary>The field at another number of points a side. Smaller ones take means, so that a coarse point stands for its surroundings; larger ones are smooth.</summary>
    public static float[] Resample(TerrainField rows, float[] from, int fromSide, int side)
    {
        if (fromSide == side)
            return (float[])from.Clone();
        var between = new float[side * fromSide]; // rows of the old field, columns of the new one
        var to = new float[side * side];
        var step = (fromSide - 1) / (float)(side - 1);
        rows.For(fromSide, z =>
        {
            for (var x = 0; x < side; x++)
                between[z * side + x] = At(from, z * fromSide, 1, fromSide, x * step, step);
        });
        rows.For(side, z =>
        {
            for (var x = 0; x < side; x++)
                to[z * side + x] = At(between, x, side, fromSide, z * step, step);
        });
        return to;
    }

    /// <summary>The field pulled this way and that by about one coarse cell: a river found on a coarse grid runs in eight directions only, and this bends it.</summary>
    /// <param name="rows">For its workers.</param>
    /// <param name="from">The field.</param>
    /// <param name="side">Its points a side.</param>
    /// <param name="coarse">Points of it to one of the coarse grid.</param>
    /// <param name="seed">For the noise.</param>
    public static float[] Winding(TerrainField rows, float[] from, int side, float coarse, uint seed)
    {
        var to = new float[from.Length];
        var (scale, pull) = (1f / (coarse * 5f), coarse * 1.3f);
        rows.For(side, z =>
        {
            for (var x = 0; x < side; x++)
            {
                var (nx, nz) = (x * scale, z * scale);
                var atX = Math.Clamp(x + pull * TerrainMaths.Noise(nx, nz, seed), 0f, side - 1.001f);
                var atZ = Math.Clamp(z + pull * TerrainMaths.Noise(nx, nz, seed + 77u), 0f, side - 1.001f);
                var (cx, cz) = ((int)atX, (int)atZ);
                var i = cz * side + cx;
                to[z * side + x] = TerrainMaths.Lerp(TerrainMaths.Lerp(from[i], from[i + 1], atX - cx),
                    TerrainMaths.Lerp(from[i + side], from[i + side + 1], atX - cx), atZ - cz);
            }
        });
        return to;
    }

    private static float At(float[] from, int start, int stride, int count, float at, float step)
    {
        if (step > 1f)
        {
            // The mean under a tent as wide as two new points.
            var (sum, all) = (0f, 0f);
            for (var i = Math.Max((int)MathF.Ceiling(at - step), 0); i <= Math.Min((int)MathF.Floor(at + step), count - 1); i++)
            {
                var weight = 1f - Math.Abs(i - at) / step + 1e-4f;
                sum += weight * from[start + i * stride];
                all += weight;
            }

            return sum / all;
        }

        // Catmull-Rom.
        var i1 = Math.Clamp((int)at, 0, count - 1);
        var t = at - i1;
        var p0 = from[start + Math.Max(i1 - 1, 0) * stride];
        var p1 = from[start + i1 * stride];
        var p2 = from[start + Math.Min(i1 + 1, count - 1) * stride];
        var p3 = from[start + Math.Min(i1 + 2, count - 1) * stride];
        return p1 + 0.5f * t * (p2 - p0 + t * (2f * p0 - 5f * p1 + 4f * p2 - p3 + t * (3f * (p1 - p2) + p3 - p0)));
    }
}
