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
        (new Vector3(3f, 0.7f, 0f), 1.5f),
        (new Vector3(-3f, 1.1f, 15f), 2.4f),
        (new Vector3(0.5f, 0.8f, 18.5f), 1.8f),
        (new Vector3(4.5f, 0.3f, 16f), 1.2f),
        (new Vector3(6f, 1.4f, -19f), 2.2f),
        (new Vector3(9.5f, 0.9f, -16f), 1.3f),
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

    /// <summary>Metres of rock above the sand at a place of <see cref="Shore.Beach"/>, also outside the patch: a headland closes the cove on either side.</summary>
    public static float Headland(float x, float z)
    {
        var side = MathF.Abs(z) - (24.5f + 6f * Noise(x * 0.16f + 40f, z * 0.05f));
        if (side <= 0f)
            return 0f;
        // Boulders and ledges on a slope, not a wall.
        var rough = 0.45f + 0.7f * Noise(x * 0.13f, z * 0.13f) + 0.4f * Noise(x * 0.37f + 9f, z * 0.37f) + 0.18f * Noise(x * 1.1f, z * 1.1f + 5f);
        var seaward = Rise((x + 44f + 3f * MathF.Sin(z * 0.2f)) / 14f);
        return 7f * (1f - MathF.Exp(-side / 5f)) * rough * seaward;
    }

    /// <summary>Whether a place of <see cref="Shore.Beach"/> is rock, not sand.</summary>
    public static bool IsRock(float x, float z)
    {
        foreach (var (middle, radius) in Rocks)
            if (new Vector2(x - middle.X, z - middle.Z).LengthSquared() < radius * radius)
                return true;
        return Headland(x, z) > 0.05f;
    }

    /// <summary>The ground of <see cref="Shore.Beach"/> without its loose rocks, also outside the patch.</summary>
    public static float BeachGround(float x, float z)
    {
        var dunes = 1.6f * Rise((x - 30f) / 25f) * (1.3f + MathF.Sin(z * 0.11f + 1f) * 0.6f + 0.3f * MathF.Sin(x * 0.17f + z * 0.07f));
        return Sand(x, z) + dunes + Headland(x, z);
    }

    // 3 m deep at the sea's edge, flatter towards the waterline at x = 8, then the dry beach. Bars and hollows along the shore make
    // the waves arrive at different times.
    private static float Sand(float x, float z)
    {
        var shoreline = 8f + 1.6f * MathF.Sin(z * 0.13f + 0.6f) + 0.7f * MathF.Sin(z * 0.31f);
        var inland = x - shoreline;
        var sand = inland < 0f ? -3f * (1f - MathF.Exp(inland / 14f)) * 1.06f : 1.9f * (1f - MathF.Exp(-inland / 14f));
        sand += 0.06f * MathF.Sin(x * 0.55f + 0.8f * MathF.Sin(z * 0.21f)) * MathF.Exp(-MathF.Abs(inland) / 12f);
        // Low mounds and hollows: the last thin water of a wave runs in tongues between them. The grid of the noise lies askew and is bent, or the tongues
        // would be as square as it is.
        var (u, v) = (0.8f * x + 0.6f * z + 0.9f * MathF.Sin(z * 0.63f), 0.8f * z - 0.6f * x + 0.9f * MathF.Sin(x * 0.71f + 2f));
        sand += 0.09f * (Noise(u * 0.29f + 70f, v * 0.29f) - 0.5f) + 0.035f * (Noise(v * 0.83f, u * 0.83f + 30f) - 0.5f);
        return sand;
    }

    // 0 to 1, smooth, with a bump about every metre.
    private static float Noise(float x, float z)
    {
        var (left, near) = (MathF.Floor(x), MathF.Floor(z));
        var (u, v) = (Rise(x - left), Rise(z - near));
        return float.Lerp(float.Lerp(Hash(left, near), Hash(left + 1f, near), u), float.Lerp(Hash(left, near + 1f), Hash(left + 1f, near + 1f), u), v);

        static float Hash(float x, float z)
        {
            var mixed = unchecked((uint)((int)x * 374761393 + (int)z * 668265263));
            mixed = unchecked((mixed ^ (mixed >> 13)) * 1274126177u);
            return ((mixed ^ (mixed >> 16)) & 0xFFFF) / 65535f;
        }
    }

    // From 0 at 0 to 1 at 1, level at both ends.
    private static float Rise(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float BeachBed(float x, float z)
    {
        var sand = BeachGround(x, z);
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
