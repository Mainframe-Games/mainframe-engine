namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a terrain (docs/worlds/terrain.md#terrains-of-entities): its chunks are drawn with levels of detail and are solid, with the water, foliage and objects of its data.
/// Where the entity is, is the corner of the map; it is never turned or scaled. What <see cref="Terrain3D"/> is for a node. Ask <see cref="Terrains"/> about the ground.
/// </summary>
/// <param name="data">The heights, layers and settings.</param>
/// <param name="material">What the ground is drawn with; <c>default</c> for matte grey, or the palette of a Faceted terrain.</param>
[Component]
public struct Terrain(ResourceHandle<TerrainData> data, ResourceHandle<Material> material = default)
{
    /// <summary>The heights, layers and settings. An edit to them shows in the same frame.</summary>
    public ResourceHandle<TerrainData> Data = data;

    /// <inheritdoc cref="Terrain3D.Material"/>
    public ResourceHandle<Material> Material = material;

    /// <summary>What ponds and lakes are drawn with; <c>default</c> for <see cref="TerrainGround.DefaultWaterMaterial"/>.</summary>
    public ResourceHandle<Material> WaterMaterial;

    /// <summary>Above 1 keeps finer levels of detail further away, below 1 drops them sooner.</summary>
    public float LodBias = 1f;

    /// <summary>The share of the plants that is drawn, from 0 to 1: for a settings menu. Nothing is rebuilt.</summary>
    public float FoliageDensity = 1f;

    /// <summary>Scales how far plants are drawn, from 0.1 to 2: for a settings menu. Nothing is rebuilt.</summary>
    public float FoliageDistance = 1f;

    /// <summary>Texels per side of the macro texture (2048: 12.5 cm over 256 m).</summary>
    public int MacroTextureResolution = TerrainMacroTexture.DefaultResolution;

    /// <summary>
    /// Bakes the ground as seen from above into a texture that surfaces with <see cref="StandardMaterial3D.TerrainBlend"/> blend towards (ADR 0175): on a worker, once the
    /// terrain is there and half a second after the last edit.
    /// </summary>
    public bool MacroTexture;

    /// <summary>False hides it. It stays solid.</summary>
    public bool Visible = true;

    internal int Slot; // in Terrains, from 1

    /// <summary>No data yet.</summary>
    public Terrain()
        : this(default(ResourceHandle<TerrainData>))
    {
    }

    /// <summary>What <paramref name="node"/> is.</summary>
    /// <param name="node">The node.</param>
    /// <exception cref="ArgumentException">It has no data.</exception>
    public static Terrain From(Terrain3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new Terrain(ResourceHandle.Of(node.Data ?? throw new ArgumentException("The node has no data.", nameof(node))), Of(node.Material))
        {
            WaterMaterial = Of(node.WaterMaterial),
            LodBias = node.LodBias,
            FoliageDensity = node.FoliageDensityScale,
            FoliageDistance = node.FoliageDistanceScale,
            MacroTexture = node.MacroTextureEnabled,
            MacroTextureResolution = node.MacroTextureResolution,
            Visible = node.Visible,
        };

        static ResourceHandle<Material> Of(Material? material) => material is null ? default : ResourceHandle.Of(material);
    }
}
