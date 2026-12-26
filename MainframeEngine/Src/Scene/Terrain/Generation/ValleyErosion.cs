namespace MainframeEngine;

/// <summary>
/// What rivers do over a very long time: valleys that join and grow on their way to the edge of the map or the sea, and slopes between them no steeper than rock can stand. It sets the
/// large layout. Put it after the shapes, and the smaller forms after it.
/// </summary>
/// <remarks>
/// <para>The more land drains through a place, and the steeper it is there, the faster it is cut down: the stream power law, solved from the mouth of each river upwards as Braun and Willett
/// describe (Geomorphology 180, 2013). It runs on coarse grids first and on finer ones after, which makes long valleys in few rounds.</para>
/// <para>It needs the whole map, so tiles made one by one do not fit each other: a <see cref="TerrainWorld"/> runs it once for all of them.</para>
/// </remarks>
public sealed class ValleyErosion : TerrainStep
{
    /// <summary>How long the rivers work: 0 not at all, 1 deep valleys, more leaves only the ranges.</summary>
    [ExportGroup("Valleys")]
    [Export(Range = "0,4,0.01")]
    public float Strength { get; set; } = 1f;

    /// <summary>The steepest that a slope stays, in degrees.</summary>
    [Export(Range = "5,80,1")]
    public float SteepestSlope { get; set; } = 42f;

    /// <summary>The smallest valleys, as metres between two points of the finest grid.</summary>
    [Export(Range = "0.25,64,0.25")]
    public float CellMeters { get; set; } = 4f;

    /// <summary>The height of the sea. Ground at it or below is not cut, and rivers end there.</summary>
    [Export]
    public float SeaMeters { get; set; } = -10_000f;

    /// <inheritdoc/>
    public override bool NeedsWholeMap => true;

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        // Grids of 2^n + 1 parts would not fit the apron, so each has its own number of points over the same land.
        var length = (field.Side - 1) * field.Spacing;
        var finest = Math.Clamp((int)MathF.Round(length / Math.Max(CellMeters, field.Spacing)) + 1, 3, field.Side);
        var sides = new List<int>();
        for (var side = finest; side >= 96; side = (side - 1) / 2 + 1)
            sides.Add(side);
        if (sides.Count == 0)
            sides.Add(finest);
        sides.Reverse();

        var steepest = TerrainMaths.Tangent(SteepestSlope);
        float[]? change = null;
        var before = 0;
        for (var level = 0; level < sides.Count; level++)
        {
            var side = sides[level];
            var ground = TerrainGrids.Resample(field, field.Heights, field.Side, side);
            if (change is not null)
            {
                var larger = TerrainGrids.Resample(field, change, before, side);
                if (level < 3)
                    larger = TerrainGrids.Winding(field, larger, side, (side - 1) / (float)(before - 1), field.Seed + (uint)level);
                for (var i = 0; i < ground.Length; i++)
                    ground[i] += larger[i];
            }

            var start = TerrainGrids.Resample(field, field.Heights, field.Side, side);
            if (level == 0)
            {
                // Bumps that only the water sees, or rivers on an even slope would run straight.
                var perPoint = length / (side - 1);
                for (var i = 0; i < ground.Length; i++)
                {
                    var (x, z) = (i % side * perPoint, i / side * perPoint);
                    ground[i] += 14f * TerrainMaths.Noise(x * (1f / 230f), z * (1f / 230f), field.Seed + 2u) + 7f * TerrainMaths.Noise(x * (1f / 95f), z * (1f / 95f), field.Seed + 3u);
                }

                ground.CopyTo(start, 0);
            }

            Carve(field, ground, side, length / (side - 1), steepest, level == 0 ? 40 : level < 3 ? 16 : 8, Strength * (level == 0 ? 1f : 0.35f), level == 0);
            for (var i = 0; i < ground.Length; i++)
                ground[i] -= start[i];
            (change, before) = (ground, side);
        }

        var added = TerrainGrids.Resample(field, change!, before, field.Side);
        field.ForRows(row =>
        {
            for (var i = row * field.Side; i < (row + 1) * field.Side; i++)
                field.Heights[i] += added[i];
        });
    }

    private void Carve(TerrainField field, float[] heights, int side, float cell, float steepest, int rounds, float strength, bool coarsest)
    {
        var drainage = new TerrainDrainage(side);
        var next = new float[heights.Length];
        // With the land measured in square metres the same strength cuts the same valleys on every grid.
        var power = strength * 0.05f / rounds;
        for (var round = 0; round < rounds; round++)
        {
            var seed = (field.Seed + (uint)(round / 4 * 7919 + side)) | 1u;
            drainage.Flood(heights, SeaMeters, field.Cancel, seed);
            // The coarsest grid finds the way out of every basin. What a finer one still has are bumps between two of its points, and soil fills them.
            if (round == 0 && coarsest)
                drainage.Breach(heights);
            else if (round == 0)
                drainage.Filled.CopyTo(heights, 0);
            foreach (var i in drainage.Order)
            {
                var to = drainage.Receiver[i];
                if (to == i)
                    continue;
                var distance = i / side == to / side || i % side == to % side ? cell : cell * 1.41421356f;
                // Rock is not the same everywhere, or all valleys would be.
                var hard = 1f + 0.6f * TerrainMaths.Noise(i % side * cell * (1f / 170f), i / side * cell * (1f / 170f), field.Seed + 1u);
                var cut = power * hard * MathF.Sqrt(drainage.Area[i]) * cell / distance;
                heights[i] = Math.Min((heights[i] + cut * heights[to]) / (1f + cut), heights[i]);
            }

            for (var slide = 0; slide < 6; slide++)
            {
                ThermalErosion.Slide(field, heights, next, side, steepest * cell, 0.8f);
                next.CopyTo(heights, 0);
            }
        }
    }
}
