namespace MainframeEngine;

/// <summary>Recipes to start from. Each call makes a new one, to change as you like.</summary>
public static class TerrainPresets
{
    /// <summary>What <see cref="Create"/> knows.</summary>
    public static IReadOnlyList<string> Names { get; } = ["alps", "hills", "canyon", "dunes", "island"];

    /// <summary>The recipe with a name of <see cref="Names"/>.</summary>
    /// <exception cref="ArgumentException">There is none.</exception>
    public static TerrainRecipe Create(string name) => new()
    {
        ResourceName = name,
        Seed = name is "alps" or "island" ? 6 : 1, // ones that show it well
        Steps = name switch
        {
            "alps" =>
            [
                new MountainShape { WidthMeters = 1300f, HeightMeters = 640f, Octaves = 5, Roughness = 0.42f, Valleys = 0.25f },
                new HillShape { WidthMeters = 340f, HeightMeters = 70f },
                new GullyErosion { WidthMeters = 190f, Strength = 0.7f, Octaves = 6 },
            ],
            "hills" =>
            [
                new HillShape { WidthMeters = 640f, HeightMeters = 210f, Octaves = 5 },
                new GullyErosion { WidthMeters = 170f, Strength = 0.6f, Octaves = 5, Slope = 0.28f, Detail = 0.7f },
            ],
            "canyon" =>
            [
                new HillShape { WidthMeters = 800f, HeightMeters = 90f, BaseMeters = 190f },
                new CanyonShape { WidthMeters = 420f, DepthMeters = 170f, Floor = 0.12f },
                new CanyonShape { SpacingMeters = 700f, WidthMeters = 170f, DepthMeters = 70f, Floor = 0.05f },
                new GullyErosion { WidthMeters = 70f, Strength = 0.45f, Octaves = 4, Slope = 0.5f },
                new Terraces { StepMeters = 28f, Sharpness = 0.75f },
            ],
            "dunes" =>
            [
                new HillShape { WidthMeters = 900f, HeightMeters = 24f, Octaves = 2 },
                new DuneShape(),
                new DuneShape { WidthMeters = 38f, HeightMeters = 3f, Winding = 1.3f },
            ],
            "island" =>
            [
                new MountainShape { WidthMeters = 1100f, HeightMeters = 380f, Valleys = 0.2f, Roughness = 0.42f },
                new HillShape { WidthMeters = 260f, HeightMeters = 40f },
                new GullyErosion { WidthMeters = 120f, Strength = 0.65f },
                new IslandShape(),
            ],
            _ => throw new ArgumentException($"There is no terrain preset '{name}'. There are: {string.Join(", ", Names)}.", nameof(name)),
        },
    };
}
