using System.Numerics;

namespace MainframeEngine;

using DrawingColor = System.Drawing.Color;

/// <summary>Recipes to start from. Each call makes a new one, to change as you like.</summary>
public static class TerrainPresets
{
    /// <summary>The splat layers of the presets' <see cref="TerrainRecipe.Surfaces"/>: a <see cref="TerrainSplatMaterial3D"/> for them has its layers in this order.</summary>
    public static IReadOnlyList<string> Layers { get; } = ["grass", "earth", "rock", "scree", "snow", "sand"];

    private const int Grass = 0, Earth = 1, Rock = 2, Scree = 3, Snow = 4, Sand = 5;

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
                new MountainShape { WidthMeters = 1400f, HeightMeters = 640f, Octaves = 5, Roughness = 0.42f, Valleys = 0.25f },
                new HillShape { WidthMeters = 340f, HeightMeters = 70f },
                new ValleyErosion { Strength = 0.7f, SteepestSlope = 58f },
                new GullyErosion { WidthMeters = 190f, Strength = 0.6f, Octaves = 6 },
                new HydraulicErosion { Strength = 0.2f, SteepestSlope = 52f, Softness = 0.05f },
                new RiversAndLakes { Lakes = 1, LakeMeters = 16f },
            ],
            "hills" =>
            [
                new HillShape { WidthMeters = 640f, HeightMeters = 210f, Octaves = 5 },
                new ValleyErosion { Strength = 0.5f, SteepestSlope = 30f },
                new GullyErosion { WidthMeters = 170f, Strength = 0.4f, Octaves = 5, Slope = 0.28f, Detail = 0.7f },
                new HydraulicErosion { Strength = 0.12f, SteepestSlope = 30f, Softness = 1f },
                new RiversAndLakes(),
            ],
            "canyon" =>
            [
                new HillShape { WidthMeters = 800f, HeightMeters = 90f, BaseMeters = 190f },
                new CanyonShape { WidthMeters = 420f, DepthMeters = 170f, Floor = 0.12f },
                new CanyonShape { SpacingMeters = 700f, WidthMeters = 170f, DepthMeters = 70f, Floor = 0.05f },
                new GullyErosion { WidthMeters = 70f, Strength = 0.45f, Octaves = 4, Slope = 0.5f },
                new Terraces { StepMeters = 28f, Sharpness = 0.75f },
                new HydraulicErosion { Rain = 0.5f, Strength = 0.07f, SteepestSlope = 64f, Softness = 0.1f, Sizes = 2 },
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
                new HydraulicErosion { Strength = 0.16f, SteepestSlope = 54f, Softness = 0.15f, SeaMeters = 0f },
                new RiversAndLakes { Lakes = 0, SeaMeters = 0f },
            ],
            _ => throw new ArgumentException($"There is no terrain preset '{name}'. There are: {string.Join(", ", Names)}.", nameof(name)),
        },
        Surfaces = name switch
        {
            "canyon" => Desert(),
            "dunes" => [new SurfaceRule { Layer = Sand, PreviewColor = Rgb(214, 178, 128) }],
            _ => Temperate(name == "alps" ? 400f : 0f, name == "island"),
        },
        Ground = name switch
        {
            "canyon" => new GroundLook { Lush = new Vector3(0.78f, 0.8f, 0.7f), Worn = new Vector3(1.25f, 1.2f, 1.12f) },
            "dunes" => new GroundLook { Lush = new Vector3(0.86f, 0.84f, 0.8f), Worn = new Vector3(1.12f, 1.12f, 1.1f), Patches = 0.6f, Wetness = 0f },
            _ => new GroundLook(),
        },
    };

    /// <summary>
    /// The land of a preset, many tiles large: with as many lakes and rivers as it has room for, and with small shapes after the rivers, which each tile adds by itself.
    /// </summary>
    /// <param name="name">One of <see cref="Names"/>.</param>
    /// <param name="sizeMeters">Metres along each side.</param>
    /// <exception cref="ArgumentException">There is none of that name.</exception>
    public static TerrainWorld CreateWorld(string name, int sizeMeters = 8192)
    {
        var recipe = Create(name);
        recipe.SizeMeters = 2048;
        var times = Math.Max(sizeMeters / 2048f * (sizeMeters / 2048f), 1f);
        foreach (var step in recipe.Steps)
            if (step is RiversAndLakes water)
                (water.Lakes, water.Rivers) = ((int)MathF.Ceiling(water.Lakes * times * 0.4f), (int)MathF.Ceiling(water.Rivers * times * 0.6f));
        if (name != "dunes")
        {
            recipe.Steps.Add(new GullyErosion { ResourceName = "gullies of the tiles", WidthMeters = 34f, Strength = name == "hills" ? 0.25f : 0.4f, Octaves = 4, Slope = 0.45f });
            recipe.Steps.Add(new HillShape { ResourceName = "bumps", WidthMeters = 26f, HeightMeters = 0.7f, BaseMeters = -0.3f, Octaves = 3 });
        }

        return new TerrainWorld { ResourceName = name, Recipe = recipe, SizeMeters = sizeMeters };
    }

    /// <summary>Grass, earth, rock and scree; snow from <paramref name="snowLine"/> up when it is more than 0, and sand at a shore.</summary>
    internal static List<SurfaceRule> Temperate(float snowLine, bool shore)
    {
        List<SurfaceRule> rules =
        [
            new() { ResourceName = "grass", Layer = Grass, PreviewColor = Rgb(98, 118, 54) },
            new() { ResourceName = "dry patches", Layer = Earth, Amount = 0.45f, PatchMeters = 90f, PatchShare = 0.3f, PreviewColor = Rgb(134, 118, 78) },
            new() { ResourceName = "earth on slopes", Layer = Earth, Amount = 0.9f, Slope = new Vector2(25f, 36f), PreviewColor = Rgb(134, 118, 78) },
        ];
        if (snowLine > 0f)
            rules.Add(new SurfaceRule { ResourceName = "stones above the grass", Layer = Scree, Amount = 0.85f, Height = new Vector2(snowLine - 170f, snowLine), PreviewColor = Rgb(150, 142, 130) });
        rules.Add(new SurfaceRule
        {
            ResourceName = "scree below cliffs",
            Layer = Scree,
            Slope = new Vector2(12f, 22f),
            SlopeLimit = new Vector2(44f, 37f),
            BelowCliffs = 1f,
            PreviewColor = Rgb(150, 142, 130),
        });
        rules.Add(new SurfaceRule { ResourceName = "rock", Layer = Rock, Slope = new Vector2(35f, 44f), PreviewColor = Rgb(128, 121, 113) });
        if (shore)
            rules.Add(new SurfaceRule { ResourceName = "beach", Layer = Sand, Height = new Vector2(5f, 2.5f), SlopeLimit = new Vector2(32f, 24f), PreviewColor = Rgb(206, 188, 150) });
        if (snowLine > 0f)
            rules.Add(new SurfaceRule
            {
                ResourceName = "snow",
                Layer = Snow,
                Height = new Vector2(snowLine - 40f, snowLine + 60f),
                SlopeLimit = new Vector2(62f, 50f),
                PreviewColor = Rgb(236, 240, 246),
            });
        rules.Add(new SurfaceRule { ResourceName = "river beds", Layer = Scree, Amount = 0.9f, Flow = new Vector2(30_000f, 120_000f), Ragged = 0.3f, PreviewColor = Rgb(150, 142, 130) });
        return rules;
    }

    private static List<SurfaceRule> Desert() =>
    [
        new() { ResourceName = "sand", Layer = Sand, PreviewColor = Rgb(186, 146, 102) },
        new() { ResourceName = "earth", Layer = Earth, Amount = 0.7f, PatchMeters = 120f, PatchShare = 0.35f, PreviewColor = Rgb(160, 108, 74) },
        new() { ResourceName = "scree below cliffs", Layer = Scree, SlopeLimit = new Vector2(40f, 34f), BelowCliffs = 1f, CliffMeters = 24f, PreviewColor = Rgb(172, 112, 78) },
        new() { ResourceName = "rock", Layer = Rock, Slope = new Vector2(30f, 40f), PreviewColor = Rgb(164, 92, 60) },
    ];

    private static DrawingColor Rgb(int r, int g, int b) => DrawingColor.FromArgb(r, g, b);
}
