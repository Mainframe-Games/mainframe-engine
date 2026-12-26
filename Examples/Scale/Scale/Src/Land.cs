using MainframeEngine;
using MainframeEngine.Ecs;

namespace Scale;

using Color = System.Drawing.Color;

/// <summary>A generated land of many tiles to fly over (docs/worlds/terrain-worlds.md).</summary>
[Component]
public struct LandPlan()
{
    [Export] public LandKind Kind;

    [Export] public int SizeMeters = 8192;
}

/// <summary>The presets of <see cref="TerrainPresets"/> to choose from.</summary>
public enum LandKind
{
    Alps,
    Hills,
    Island,
}

/// <summary>Builds the land of a <see cref="LandPlan"/>.</summary>
internal static class Land
{
    public static void Build(World world)
    {
        world.SetResource(new FlownLand(null));
        if (world.Resource<SceneEntities>().Find("land") is not { IsNull: false } entity)
            return;
        var plan = world.Get<LandPlan>(entity);
        var preset = plan.Kind.ToString().ToLowerInvariant();
        var path = $"Assets/Worlds/{preset}_{plan.SizeMeters}.mfres";
        if (!ResourceLoader.Exists(path))
        {
            Log.Info($"[Scale] Making the map of the land '{path}'. It takes a minute, once.");
            var made = TerrainPresets.CreateWorld(preset, plan.SizeMeters);
            made.MakeMap();
            ResourceSaver.Save(made, path);
            made.SaveMap();
        }

        var land = ResourceLoader.Load<TerrainWorld>(path);
        land.Material = Ground(land.Recipe!);
        var grass = land.Recipe!.Surfaces.First(static rule => rule.ResourceName == "grass");
        land.FoliageTypes = GrassMesh.Meadow(1u << grass.Layer, grass.PreviewColor);
        world.SetResource(new FlownLand(land));
        world.Spawn(new StreamedWorld(ResourceHandle.Of(new StreamedCells { Land = land })));
    }

    // The colours of the surfaces, without textures.
    private static TerrainSplatMaterial3D Ground(TerrainRecipe recipe)
    {
        var tints = new Color[recipe.Surfaces.Max(static rule => rule.Layer) + 1];
        Array.Fill(tints, Color.Gray);
        foreach (var rule in recipe.Surfaces)
            tints[rule.Layer] = rule.PreviewColor;
        return new TerrainSplatMaterial3D { Layers = [.. tints.Select(static tint => new TerrainLayer { Tint = tint })] };
    }
}

/// <summary>The land that a <see cref="Flight"/> keeps above; null in a scene without one.</summary>
public sealed record FlownLand(TerrainWorld? Land)
{
    private const float Above = 90f;
    private const float Ahead = 600f;

    /// <summary>How high to fly at a place: over what is below and ahead.</summary>
    public float HeightAt(float x, float z)
    {
        var highest = float.MinValue;
        for (var ahead = 0f; ahead <= Ahead; ahead += 50f)
            highest = MathF.Max(highest, Land!.HeightAt(x, z - ahead) - ahead * 0.4f);
        return highest + Above;
    }
}
