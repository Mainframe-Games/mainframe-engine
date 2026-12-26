using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>
/// Gullies and the ridges between them, cut into the slopes of any land. It looks at each point alone, so it is fast, and tiles made one by one fit each other.
/// </summary>
/// <remarks>
/// <para>The method is Rune Skovbo Johansen's (https://blog.runevision.com/2026/03/fast-and-gorgeous-erosion-filter.html), written here from the article's description and not
/// from its published code. Stripes run down the slope: each cell of a grid lays its own through a point of its own, and between cells the waves are mixed as directions, so
/// they join without an edge. Every smaller size follows the slope that the larger ones made, and that is where the branches come from.</para>
/// <para>It does not know where water would run: a gully can end halfway down.</para>
/// </remarks>
public sealed class GullyErosion : TerrainStep
{
    /// <summary>From one large gully to the next.</summary>
    [Export(Range = "2,2048,1")]
    public float WidthMeters { get; set; } = 120f;

    /// <summary>How deep they are cut: 0 not at all, 1 as deep as the slope can take.</summary>
    [ExportGroup("Gullies")]
    [Export(Range = "0,2,0.01")]
    public float Strength { get; set; } = 0.6f;

    /// <summary>How many sizes of gullies there are, each half as wide as the one before. Sizes under four points of the grid are left out.</summary>
    [Export(Range = "1,8,1")]
    public int Octaves { get; set; } = 5;

    /// <summary>How deep each size is for its width, against the one before.</summary>
    [Export(Range = "0,1.5,0.01")]
    public float Detail { get; set; } = 0.85f;

    /// <summary>The steepness (height over distance) at which gullies are half as deep as they get. Flatter ground is left alone.</summary>
    [Export(Range = "0.01,4,0.01")]
    public float Slope { get; set; } = 0.35f;

    /// <inheritdoc/>
    public override int Apron => 1;

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var ground = (float[])field.Heights.Clone();
        var side = field.Side;
        var octaves = 0;
        for (var width = Math.Max(WidthMeters, 0.01f); octaves < Octaves && width >= 4f * field.Spacing; width *= 0.5f)
            octaves++;
        var slopeSquared = Slope * Slope;
        field.ForRows(row =>
        {
            var (above, below) = (Math.Max(row - 1, 0) * side, Math.Min(row + 1, side - 1) * side);
            var z = field.Z(row);
            var perZ = 1f / ((below - above) / side * field.Spacing);
            for (var column = 0; column < side; column++)
            {
                var (left, right) = (Math.Max(column - 1, 0), Math.Min(column + 1, side - 1));
                var i = row * side + column;
                var slopeX = (ground[row * side + right] - ground[row * side + left]) / ((right - left) * field.Spacing);
                var slopeZ = (ground[below + column] - ground[above + column]) * perZ;
                var x = field.X(column);
                var (cut, ridge, ridges) = (0f, 0f, 0f);
                var (width, depth, share) = (WidthMeters, Strength * 0.16f, 1f);
                for (var octave = 0; octave < octaves; octave++)
                {
                    var square = slopeX * slopeX + slopeZ * slopeZ;
                    if (square < 1e-8f)
                        break;
                    var perLength = 1f / MathF.Sqrt(square);
                    var (acrossX, acrossZ) = (-slopeZ * perLength, slopeX * perLength);
                    var wave = Stripes(x, z, acrossX, acrossZ, 1f / width, field.Seed + (uint)octave * 7919u, out var rise);
                    var deep = depth * square / (square + slopeSquared);
                    cut += deep * width * wave;
                    slopeX += deep * rise * acrossX;
                    slopeZ += deep * rise * acrossZ;
                    ridge += share * wave * (square / (square + slopeSquared));
                    ridges += share;
                    width *= 0.5f;
                    depth *= Detail;
                    share *= 0.6f;
                }

                field.Heights[i] = ground[i] + cut;
                if (ridges > 0f)
                    field.Ridges[i] = Math.Clamp(1.3f * ridge / ridges, -1f, 1f);
            }
        });
    }

    /// <summary>
    /// Stripes across a direction, one a unit of 1 / <paramref name="perMeter"/>: −1 in the sharp bottom of a gully, 1 on the round crest. <paramref name="rise"/> is how fast that
    /// changes along the direction, in units.
    /// </summary>
    private static float Stripes(float x, float z, float acrossX, float acrossZ, float perMeter, uint seed, out float rise)
    {
        const float cell = 1.1f; // of the stripes' width
        const float reach = 1.5f; // in cells: a point always has some within it
        var (px, pz) = (x * perMeter / cell, z * perMeter / cell);
        var (firstX, firstZ) = ((int)MathF.Floor(px - 0.5f) - 1, (int)MathF.Floor(pz - 0.5f) - 1);
        var (cos, sin, all) = (0f, 0f, 0f);
        for (var cz = firstZ; cz < firstZ + 4; cz++)
        {
            for (var cx = firstX; cx < firstX + 4; cx++)
            {
                var (jitterX, jitterZ) = Pair(Hash(cx, cz, seed));
                var (dx, dz) = (px - (cx + 0.15f + 0.7f * jitterX), pz - (cz + 0.15f + 0.7f * jitterZ));
                var weight = 1f - (dx * dx + dz * dz) * (1f / (reach * reach));
                if (weight <= 0f)
                    continue;
                weight *= weight * weight;
                var turns = (dx * acrossX + dz * acrossZ) * cell;
                cos += weight * CosTurns(turns);
                sin += weight * SinTurns(turns);
                all += weight;
            }
        }

        // Where the cells agree the wave is a full one. Where they cancel out it fades, instead of jumping.
        var length = MathF.Sqrt(cos * cos + sin * sin);
        var scale = 1f / Math.Max(length, 0.35f * all);
        (cos, sin) = (cos * scale, sin * scale);
        var half = MathF.Sqrt(0.5f * Math.Max(1f + cos, 0f) + 0.01f); // half the angle makes round crests and sharp creases
        rise = -MathF.Tau * 0.5f * sin / half;
        return 2f * half - 1f;
    }
}
