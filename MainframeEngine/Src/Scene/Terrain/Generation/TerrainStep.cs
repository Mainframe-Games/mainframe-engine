using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// One step of a <see cref="TerrainRecipe"/>: it takes the heights that the steps before it left, and changes them. A game can add its own by deriving from this,
/// <see cref="TerrainShape"/> or <see cref="TerrainChanger"/>. Such a step has to follow the rule of the generator: only + − × ÷ and square roots decide a height, never
/// <see cref="MathF.Sin"/>, <see cref="MathF.Pow"/> and the like, or the land differs from machine to machine.
/// </summary>
public abstract class TerrainStep : Resource
{
    /// <summary>A step that is off is skipped. The others keep their shapes.</summary>
    [Export]
    public bool Enabled { get; set; } = true;

    /// <summary>Added to the recipe's seed for this step only: another arrangement of the same kind.</summary>
    [Export]
    public int SeedOffset { get; set; }

    /// <summary>How much of the step's change is kept: 0 none, 1 all.</summary>
    [Export(Range = "0,1,0.01")]
    public float Amount { get; set; } = 1f;

    /// <summary>With more than 0, the step works only in patches of about this many metres.</summary>
    [ExportGroup("Patches")]
    [Export(Range = "0,8192,1")]
    public float PatchMeters { get; set; }

    /// <summary>The share of the land that the patches cover, roughly.</summary>
    [Export(Range = "0,1,0.01")]
    public float PatchShare { get; set; } = 0.5f;

    /// <summary>How many points beyond the edge the step reads around each point.</summary>
    public virtual int Apron => 0;

    /// <summary>
    /// Whether a point depends on land far away, as with water that runs from tile to tile. In a <see cref="TerrainWorld"/> such a step, and all before it, work on the coarse map of the
    /// whole world, and those after the last of them on the tiles.
    /// </summary>
    public virtual bool NeedsWholeMap => false;

    /// <summary>Changes the field.</summary>
    protected internal abstract void Apply(TerrainField field);

    internal void Run(TerrainField field)
    {
        var amount = Math.Clamp(Amount, 0f, 1f);
        if (!Enabled || amount == 0f)
            return;
        if (amount == 1f && PatchMeters <= 0f)
        {
            Apply(field);
            return;
        }

        var (heights, ridges) = ((float[])field.Heights.Clone(), (float[])field.Ridges.Clone());
        Apply(field);
        var seed = field.Seed ^ 0x5BD1E995u;
        var patch = PatchMeters > 0f ? 1f / PatchMeters : 0f;
        var edge = 1f - 2f * Math.Clamp(PatchShare, 0f, 1f);
        field.ForRows(z =>
        {
            for (var x = 0; x < field.Side; x++)
            {
                var kept = amount;
                if (patch > 0f)
                    kept *= TerrainMaths.Smooth(edge - 0.2f, edge + 0.2f, 1.6f * TerrainMaths.Noise(field.X(x) * patch, field.Z(z) * patch, seed));
                var i = z * field.Side + x;
                field.Heights[i] = TerrainMaths.Lerp(heights[i], field.Heights[i], kept);
                field.Ridges[i] = TerrainMaths.Lerp(ridges[i], field.Ridges[i], kept);
            }
        });
    }
}

/// <summary>How a <see cref="TerrainShape"/> joins the land that is there.</summary>
public enum TerrainShapeBlend : byte
{
    /// <summary>Its height is added.</summary>
    Add,

    /// <summary>The higher of the two stays.</summary>
    Highest,

    /// <summary>The lower of the two stays.</summary>
    Lowest,

    /// <summary>Only the shape stays.</summary>
    Replace,
}

/// <summary>A step that brings a shape of its own: hills, mountains, dunes.</summary>
public abstract class TerrainShape : TerrainStep
{
    /// <summary>How the shape joins what is there.</summary>
    [ExportGroup("Shape")]
    [Export]
    public TerrainShapeBlend Blend { get; set; }

    /// <summary>Raises (or lowers) the whole shape, in metres.</summary>
    [Export]
    public float BaseMeters { get; set; }

    /// <summary>The height of the shape at a place of the world, in metres.</summary>
    protected abstract float HeightAt(float x, float z, uint seed);

    /// <summary>Called once before the points, for what a shape has to load or work out.</summary>
    protected virtual void Prepare()
    {
    }

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        Prepare();
        field.ForRows(row =>
        {
            var z = field.Z(row);
            for (var column = 0; column < field.Side; column++)
            {
                var i = row * field.Side + column;
                var shape = BaseMeters + HeightAt(field.X(column), z, field.Seed);
                var ground = field.Heights[i];
                field.Heights[i] = Blend switch
                {
                    TerrainShapeBlend.Highest => Math.Max(ground, shape),
                    TerrainShapeBlend.Lowest => Math.Min(ground, shape),
                    TerrainShapeBlend.Replace => shape,
                    _ => ground + shape,
                };
            }
        });
    }
}

/// <summary>A step that changes each height by itself, knowing only the height and the place.</summary>
public abstract class TerrainChanger : TerrainStep
{
    /// <summary>The new height of a point.</summary>
    protected abstract float Change(float height, float x, float z, uint seed);

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        field.ForRows(row =>
        {
            var z = field.Z(row);
            for (var column = 0; column < field.Side; column++)
            {
                var i = row * field.Side + column;
                field.Heights[i] = Change(field.Heights[i], field.X(column), z, field.Seed);
            }
        });
    }
}
