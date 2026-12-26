using System.Numerics;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>
/// Makes the ground map of a generated terrain from its <see cref="GroundLook"/>: how much the colour of each cell changes, and how wet it is. The same on every machine and in every tile.
/// </summary>
internal sealed class TerrainGroundMap
{
    /// <summary>A cell that changes nothing: colour × 1 and dry.</summary>
    public const uint Neutral = 0x00808080u;

    /// <summary>What wet ground reflects of what it reflects dry, with <paramref name="wetness"/> from 0 to 255: as in <c>TerrainSplat.vk.frag.slang</c>.</summary>
    public static Vector3 Darken(float wetness) => Vector3.One + (new Vector3(0.57f, 0.52f, 0.5f) - Vector3.One) * (wetness / 255f);

    /// <summary>How rough wet ground is at most: damp, not a mirror. Smoother ground turns white towards a low sun.</summary>
    public const float WetRoughness = 0.85f;

    private const float WetReach = 7f; // metres beside a stream that are wet
    private const float Bend = 12f;    // metres to both sides that tell a crest from a hollow
    private const float Damp = 6f, Soaked = 21f; // drainage, as its fourth root: 1 300 and 190 000 m²
    private const float WetFrom = 12.5f, WetTo = 19f;

    private readonly GroundLook _look;
    private readonly float _spacing;
    private readonly uint _seed;
    private readonly int _bend;
    private readonly int[] _far;
    private readonly int[] _near;

    public TerrainGroundMap(TerrainRecipe recipe, GroundLook look, float spacing)
    {
        (_look, _spacing, _seed) = (look, spacing, Hash(recipe.Seed, 4271, 0x6C00Bu));
        _bend = Math.Max((int)MathF.Round(Bend / spacing), 1);
        _far = Steps(Math.Clamp(look.ReachMeters, 1f, 512f));
        _near = Steps(WetReach);
        Apron = Math.Max(_far.Sum(), _bend) + 1 + 2;
    }

    /// <summary>How many points around the terrain it reads.</summary>
    public int Apron { get; }

    // 1, 2, 4 … points: together they reach every distance up to their sum.
    private int[] Steps(float meters)
    {
        var steps = new List<int>();
        var sum = 0;
        for (var step = 1; sum == 0 || sum * _spacing < meters; sum += step, step *= 2)
            steps.Add(step);
        return [.. steps];
    }

    /// <summary>The map for the cells of a terrain in the middle of <paramref name="field"/>.</summary>
    /// <inheritdoc cref="TerrainSurfaces.Weights" path="/param"/>
    public uint[] Make(TerrainField field, int apron, int cells)
    {
        var side = field.Side;
        var drains = new float[side * side];
        field.ForRows(z =>
        {
            for (var i = z * side; i < (z + 1) * side; i++)
            {
                var flow = field.FlowOrNull is { } all ? MathF.Sqrt(MathF.Sqrt(Math.Max(all[i], 0f))) : 0f;
                drains[i] = field.WaterOrNull?[i] > 0f ? Math.Max(flow, Soaked) : flow;
            }
        });
        var moist = Soften(field, Spread(field, drains, _far, (Soaked - Damp) / Math.Max(_look.ReachMeters, 1f), 2.2f));
        var wet = _look.Wetness > 0f ? Soften(field, Spread(field, drains, _near, (WetTo - WetFrom) / WetReach, 9f)) : null;

        var texels = new uint[cells * cells];
        field.ForRows(row =>
        {
            row -= apron;
            if ((uint)row >= (uint)cells)
                return;
            for (var column = 0; column < cells; column++)
                texels[row * cells + column] = Cell(field, moist, wet, column + apron, row + apron);
        });
        return texels;
    }

    private uint Cell(TerrainField field, float[] moist, float[]? wet, int column, int row)
    {
        var (x, z) = (field.X(column) + 0.5f * _spacing, field.Z(row) + 0.5f * _spacing);
        var lush = Smooth(Damp, Soaked, Mean(field, moist, column, row));
        var height = Mean(field, field.Heights, column, row);
        var around = 0.25f * (Mean(field, field.Heights, column - _bend, row) + Mean(field, field.Heights, column + _bend, row) +
                              Mean(field, field.Heights, column, row - _bend) + Mean(field, field.Heights, column, row + _bend));
        var bend = (height - around) / (_bend * _spacing); // above 0 on a crest
        var worn = 0.65f * Smooth(0.01f, 0.16f, bend) + 0.35f * Smooth(0.1f, 0.9f, Mean(field, field.Ridges, column, row));
        lush += 0.45f * Smooth(0.01f, 0.14f, -bend);
        var scale = 1f / Math.Max(_look.PatchMeters, 1f);
        var patches = Noise(x * scale, z * scale, _seed) + 0.5f * Noise(x * scale * 2.9f, z * scale * 2.9f, _seed + 1) + 0.25f * Noise(x * scale * 8.3f, z * scale * 8.3f, _seed + 2);
        var share = Math.Clamp(lush - worn * (1f - 0.7f * Math.Min(lush, 1f)) - _look.Patches * patches, -1f, 1f);
        var color = share > 0f ? Vector3.One + (_look.Lush - Vector3.One) * share : Vector3.One + (_look.Worn - Vector3.One) * -share;
        var soaked = wet is null ? 0f : Smooth(WetFrom, WetTo, Mean(field, wet, column, row)) * Math.Min(_look.Wetness, 1f);
        if (field.WaterOrNull is { } water && soaked > 0f)
        {
            // Below the surface of a lake the ground is dark, but nothing shines: that is the water's part.
            var under = Smooth(0f, 0.3f, Mean(field, water, column, row));
            color *= Darken(soaked * under * 255f);
            soaked *= 1f - under;
        }

        return Byte(color.X * 128f) | Byte(color.Y * 128f) << 8 | Byte(color.Z * 128f) << 16 | Byte(soaked * 255f) << 24;

        static uint Byte(float value) => (uint)Math.Clamp(MathF.Floor(value + 0.5f), 0f, 255f);
    }

    // Carries the water of each point to those around it, a little less with every metre, and much less uphill.
    private float[] Spread(TerrainField field, float[] from, int[] steps, float perMeter, float perMeterUp)
    {
        var (side, heights) = (field.Side, field.Heights);
        var (now, next) = ((float[])from.Clone(), new float[from.Length]);
        foreach (var step in steps)
        {
            var (straight, slanted) = (step * _spacing * perMeter, step * _spacing * perMeter * 1.41421356f);
            var (source, target) = (now, next);
            field.ForRows(z =>
            {
                var row = z * side;
                source.AsSpan(row, side).CopyTo(target.AsSpan(row));
                for (var dz = -step; dz <= step; dz += step)
                {
                    if ((uint)(z + dz) >= (uint)side)
                        continue;
                    for (var dx = -step; dx <= step; dx += step)
                    {
                        if (dx == 0 && dz == 0)
                            continue;
                        var (first, count) = (Math.Max(-dx, 0), side - step * Math.Abs(dx / step));
                        if (count <= 0)
                            continue;
                        var there = (z + dz) * side + first + dx;
                        Carry(target.AsSpan(row + first, count), heights.AsSpan(row + first, count), source.AsSpan(there, count), heights.AsSpan(there, count), dx == 0 || dz == 0 ? straight : slanted, perMeterUp);
                    }
                }
            });
            (now, next) = (next, now);
        }

        return now;
    }

    // Many points at a time, and each of them as one alone would come out: only −, × and the larger of two.
    private static void Carry(Span<float> to, ReadOnlySpan<float> heights, ReadOnlySpan<float> from, ReadOnlySpan<float> heightsThere, float less, float perMeterUp)
    {
        var i = 0;
        for (; i <= to.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var up = Vector.Max(new Vector<float>(heights[i..]) - new Vector<float>(heightsThere[i..]), Vector<float>.Zero);
            Vector.Max(new Vector<float>(to[i..]), new Vector<float>(from[i..]) - new Vector<float>(less) - up * new Vector<float>(perMeterUp)).CopyTo(to[i..]);
        }

        for (; i < to.Length; i++)
            to[i] = Math.Max(to[i], from[i] - less - Math.Max(heights[i] - heightsThere[i], 0f) * perMeterUp);
    }

    // Three by three points, twice: no edge of the steps above stays.
    private static float[] Soften(TerrainField field, float[] values)
    {
        var side = field.Side;
        var other = new float[values.Length];
        for (var pass = 0; pass < 2; pass++)
        {
            var (source, target) = (values, other);
            field.ForRows(z =>
            {
                var (up, here, down) = (Math.Max(z - 1, 0) * side, z * side, Math.Min(z + 1, side - 1) * side);
                for (var x = 0; x < side; x++)
                {
                    var (left, right) = (Math.Max(x - 1, 0), Math.Min(x + 1, side - 1));
                    target[here + x] = (source[up + left] + source[up + right] + source[down + left] + source[down + right] +
                                        2f * (source[up + x] + source[down + x] + source[here + left] + source[here + right]) + 4f * source[here + x]) * 0.0625f;
                }
            });
            (values, other) = (other, values);
        }

        return values;
    }

    private static float Mean(TerrainField field, float[] of, int column, int row)
    {
        var last = field.Side - 1;
        var (left, right) = (Math.Clamp(column, 0, last), Math.Clamp(column + 1, 0, last));
        var (up, down) = (Math.Clamp(row, 0, last) * field.Side, Math.Clamp(row + 1, 0, last) * field.Side);
        return 0.25f * (of[up + left] + of[up + right] + of[down + left] + of[down + right]);
    }
}
