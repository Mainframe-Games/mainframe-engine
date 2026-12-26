namespace Beach;

/// <summary>What the bed looks like and where the water is at the start.</summary>
public enum Shore
{
    /// <summary>A plain slope out of the sea with a block of water at its foot, which rolls up it.</summary>
    Slope,

    /// <summary>Humps and hollows, some of them islands, in still water.</summary>
    Uneven,

    /// <summary>A flat basin with the water tilted to one side.</summary>
    Basin,

    /// <summary>A flat bed, wet to a depth of <see cref="Shores.DamDepth"/> on the one half and dry on the other.</summary>
    Dam,
}

/// <summary>Heights in metres at a place of a square patch with the middle at 0.</summary>
public static class Shores
{
    public const float DamDepth = 1f;

    // Not 0, so that adding depth to bed rounds as it does anywhere else.
    private const float StillLevel = 0.37f;

    public static float Bed(Shore shore, float size, float x, float z) => shore switch
    {
        Shore.Slope => -3f + 5f * (x / size + 0.5f),
        Shore.Uneven => -1f + 0.9f * MathF.Sin(x * 0.9f) * MathF.Cos(z * 0.7f) + 0.9f * MathF.Sin(x * 0.31f + z * 0.23f),
        _ => 0f,
    };

    /// <summary>The height of the water's surface; below the bed where it is dry.</summary>
    public static float Level(Shore shore, float size, float x, float z) => shore switch
    {
        Shore.Slope => x < -0.3f * size ? 1f : 0f,
        Shore.Uneven => StillLevel,
        Shore.Basin => 1f + 0.6f * x / size,
        _ => x < 0f ? DamDepth : 0f,
    };
}
