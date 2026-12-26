using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// How the colours of a generated land vary from place to place, whatever lies there: greener where water gathers, paler where the ground is worn, and dark and smooth where it is
/// wet. The generator writes it into the ground map of the terrain (<see cref="TerrainLayers.Ground"/>), and <see cref="TerrainSplatMaterial3D"/> draws its layers with it.
/// </summary>
[EditorIcon("palette")]
public sealed class GroundLook : Resource
{
    /// <summary>What the colour of the ground is multiplied by, at most, where water gathers: valley floors, hollows and the banks of streams. 1 leaves it as it is.</summary>
    [Export]
    public Vector3 Lush { get; set; } = new(0.5f, 0.78f, 0.42f);

    /// <summary>The same for ground that is worn and dry: crests, spurs and the edges of slopes.</summary>
    [Export]
    public Vector3 Worn { get; set; } = new(1.8f, 1.38f, 1.2f);

    /// <summary>How far from a stream its water still shows, in metres, on flat ground. Higher ground stays dry nearer to it.</summary>
    [Export(Range = "4,128,1")]
    public float ReachMeters { get; set; } = 30f;

    /// <summary>How large the patches of drier and greener ground are that have no other reason, in metres.</summary>
    [Export(Range = "16,4096,1")]
    public float PatchMeters { get; set; } = 460f;

    /// <summary>How much those patches show.</summary>
    [Export(Range = "0,1,0.01")]
    public float Patches { get; set; } = 0.8f;

    /// <summary>How wet the ground is beside streams and lakes: 1 is soaked.</summary>
    [Export(Range = "0,1,0.01")]
    public float Wetness { get; set; } = 1f;
}
