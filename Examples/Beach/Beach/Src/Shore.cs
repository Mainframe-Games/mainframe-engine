using System.Numerics;

namespace Beach;

/// <summary>What the bed looks like and where the water is at the start.</summary>
public enum Shore
{
    /// <summary>A plain slope out of the sea with a block of water at its foot, which rolls up it.</summary>
    Slope,

    /// <summary>Sand that rises out of the sea, with rocks on it, and waves that come in.</summary>
    Beach,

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

    /// <summary>The rocks of <see cref="Shore.Beach"/>: the middle of the top, in metres above the still sea, and the radius. The first stands alone in the shallows.</summary>
    public static readonly (Vector3 Middle, float Radius)[] Rocks =
    [
        (new Vector3(3f, 0.45f, 0f), 1.5f),
        (new Vector3(-3f, 0.35f, 15f), 2.4f),
        (new Vector3(0.5f, 0.6f, 18.5f), 1.8f),
        (new Vector3(4.5f, 0.3f, 16f), 1.2f),
        (new Vector3(6f, 0.7f, -19f), 2.2f),
        (new Vector3(9.5f, 0.6f, -16f), 1.3f),
    ];

    // Not 0, so that adding depth to bed rounds as it does anywhere else.
    private const float StillLevel = 0.37f;

    public static float Bed(Shore shore, float size, float x, float z) => shore switch
    {
        Shore.Slope => -3f + 5f * (x / size + 0.5f),
        Shore.Beach => BeachBed(x, z),
        Shore.Uneven => -1f + 0.9f * MathF.Sin(x * 0.9f) * MathF.Cos(z * 0.7f) + 0.9f * MathF.Sin(x * 0.31f + z * 0.23f),
        _ => 0f,
    };

    // 3 m deep at the sea's edge, flatter towards the waterline at x = 8, then the dry beach. Bars and hollows along the shore make
    // the waves arrive at different times.
    private static float BeachBed(float x, float z)
    {
        var shoreline = 8f + 1.6f * MathF.Sin(z * 0.13f + 0.6f) + 0.7f * MathF.Sin(z * 0.31f);
        var inland = x - shoreline;
        var sand = inland < 0f ? -3f * (1f - MathF.Exp(inland / 14f)) * 1.06f : 1.9f * (1f - MathF.Exp(-inland / 14f));
        sand += 0.06f * MathF.Sin(x * 0.55f + 0.8f * MathF.Sin(z * 0.21f)) * MathF.Exp(-MathF.Abs(inland) / 12f);
        foreach (var (middle, radius) in Rocks)
        {
            var from = new Vector2(x - middle.X, z - middle.Z).LengthSquared() / (radius * radius);
            if (from < 1f)
                sand = MathF.Max(sand, sand + (middle.Y - sand) * MathF.Sqrt(1f - from));
        }

        return sand;
    }

    /// <summary>The height of the water's surface; below the bed where it is dry.</summary>
    public static float Level(Shore shore, float size, float x, float z) => shore switch
    {
        Shore.Slope => x < -0.3f * size ? 1f : 0f,
        Shore.Beach => 0f,
        Shore.Uneven => StillLevel,
        Shore.Basin => 1f + 0.6f * x / size,
        _ => x < 0f ? DamDepth : 0f,
    };
}
