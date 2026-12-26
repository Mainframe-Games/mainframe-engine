namespace MainframeEngine;

/// <summary>
/// Loose ground that slides until it lies no steeper than it can: cones of scree under cliffs, soft edges, no needles. What comes off the top lies at the bottom; nothing is lost.
/// </summary>
public sealed class ThermalErosion : TerrainStep
{
    /// <summary>The steepest that the ground stays, in degrees. Scree lies at about 35, wet earth at 45.</summary>
    [ExportGroup("Slides")]
    [Export(Range = "5,80,1")]
    public float SteepestSlope { get; set; } = 38f;

    /// <summary>How often the ground may slide by one point of the grid.</summary>
    [Export(Range = "1,64,1")]
    public int Rounds { get; set; } = 12;

    /// <summary>How fast it goes: 1 is the fastest that still comes to rest.</summary>
    [Export(Range = "0,1,0.01")]
    public float Strength { get; set; } = 0.6f;

    /// <inheritdoc/>
    public override int Apron => Math.Max(Rounds, 0);

    /// <inheritdoc/>
    public override bool NeedsWholeMap => true;

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var before = (float[])field.Heights.Clone();
        var (heights, next) = (field.Heights, new float[field.Heights.Length]);
        var steepest = TerrainMaths.Tangent(SteepestSlope) * field.Spacing;
        for (var round = 0; round < Rounds; round++)
        {
            Slide(field, heights, next, field.Side, steepest, Math.Clamp(Strength, 0f, 1f));
            (heights, next) = (next, heights);
        }

        field.Heights = heights;
        var deposit = field.Deposit;
        field.ForRows(row =>
        {
            for (var i = row * field.Side; i < (row + 1) * field.Side; i++)
                deposit[i] = Math.Max(deposit[i] + heights[i] - before[i], 0f);
        });
    }

    /// <summary>One round. Each point works out what passes between it and its neighbours, so both sides of a pair find the same and no row writes another.</summary>
    /// <param name="rows">For its workers.</param>
    /// <param name="from">The heights.</param>
    /// <param name="to">Takes the new ones.</param>
    /// <param name="side">Points a side.</param>
    /// <param name="steepest">The most that two points side by side may differ.</param>
    /// <param name="strength">From 0 to 1.</param>
    /// <param name="creep">The share of a difference that evens out on any slope.</param>
    internal static void Slide(TerrainField rows, float[] from, float[] to, int side, float steepest, float strength, float creep = 0f)
    {
        var share = strength * 0.125f;
        var steepestAcross = steepest * 1.41421356f;
        rows.For(side, z =>
        {
            for (var x = 0; x < side; x++)
            {
                var i = z * side + x;
                var h = from[i];
                var moved = 0f;
                var (left, right, up, down) = (x > 0, x < side - 1, z > 0, z < side - 1);
                if (left)
                    moved += Passes(from[i - 1] - h, steepest, creep);
                if (right)
                    moved += Passes(from[i + 1] - h, steepest, creep);
                if (up)
                    moved += Passes(from[i - side] - h, steepest, creep);
                if (down)
                    moved += Passes(from[i + side] - h, steepest, creep);
                if (left && up)
                    moved += Passes(from[i - side - 1] - h, steepestAcross, creep);
                if (right && up)
                    moved += Passes(from[i - side + 1] - h, steepestAcross, creep);
                if (left && down)
                    moved += Passes(from[i + side - 1] - h, steepestAcross, creep);
                if (right && down)
                    moved += Passes(from[i + side + 1] - h, steepestAcross, creep);
                to[i] = h + share * moved;
            }
        });

        static float Passes(float difference, float steepest, float creep) =>
            creep * difference + (difference > steepest ? difference - steepest : difference < -steepest ? difference + steepest : 0f);
    }
}
