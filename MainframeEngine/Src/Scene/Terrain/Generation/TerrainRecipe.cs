namespace MainframeEngine;

/// <summary>
/// How to make a landscape: a seed and a list of steps, from the large shapes to the small ones. <see cref="TerrainGenerator"/> makes <see cref="TerrainData"/> of it. The same
/// recipe gives the same land on every machine.
/// </summary>
[EditorIcon("mountain")]
public sealed class TerrainRecipe : Resource
{
    /// <summary>Another number, another land of the same kind.</summary>
    [Export]
    public int Seed { get; set; } = 1;

    /// <summary>Metres along each side of a terrain made from it.</summary>
    [Export(Range = "16,2048,1")]
    public int SizeMeters { get; set; } = 2048;

    /// <summary>Metres between two heights.</summary>
    [Export(Range = "0.25,16,0.25")]
    public float VertexSpacing { get; set; } = 1f;

    /// <summary>What is done, first to last.</summary>
    [Export]
    public List<TerrainStep> Steps { get; set; } = [];

    /// <summary>What lies on the land: each rule is laid over the ones before it. Without any, the generator leaves the paint of the terrain alone.</summary>
    [Export]
    public List<SurfaceRule> Surfaces { get; set; } = [];

    /// <summary>How the colours of the surfaces vary over the land, and where it is wet. Null: each layer looks the same everywhere.</summary>
    [Export]
    public GroundLook? Ground { get; set; }
}
