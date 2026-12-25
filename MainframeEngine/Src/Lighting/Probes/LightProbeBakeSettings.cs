using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// How light probes are baked: where in their box they are, and how much work a bake, a re-bake and a relight may do. The entities with an <see cref="Ecs.LightProbeBake"/> share one (docs/rendering/lights-of-entities.md#baking-probes).
/// </summary>
[EditorIcon("bulb")]
public sealed class LightProbeBakeSettings : Resource
{
    /// <summary>How the probes fill their box.</summary>
    [Export]
    public ProbeLayout Layout { get; set; } = ProbeLayout.Box;

    /// <summary>Metres between probes. Y is not used by <see cref="ProbeLayout.TerrainFollowing"/>.</summary>
    [Export]
    public Vector3 ProbeSpacing { get; set; } = new(2f, 2f, 2f);

    /// <summary><see cref="ProbeLayout.TerrainFollowing"/>: how high above the ground the layers are, in metres, increasing, at most eight.</summary>
    [Export]
    public float[] LayerHeights { get; set; } = [0.3f, 1.2f, 2.5f, 4.5f, 7.5f, 12f, 18f, 27f];

    /// <summary>
    /// Terrain-following: the ground height at world (x, z), for a ground that is not a <see cref="Ecs.Terrain"/> (a generated
    /// mesh, a heightmap). Wins over <see cref="Ecs.LightProbeBake.Terrain"/>. Code only (a delegate is not serialised); sampled on the main
    /// thread once per column when a bake starts and when the bake hash is checked, never on a worker. Null: the terrain,
    /// else flat layers at the entity's height (with a warning).
    /// </summary>
    public Func<float, float, float>? GroundHeight { get; set; }

    /// <summary>Rays per probe for how much of the sky it sees.</summary>
    [Export(Range = "16,4096,1")]
    public int RaysPerProbe { get; set; } = 256;

    /// <summary>How often light bounces; 0 bakes only how much of the sky there is.</summary>
    [Export(Range = "0,8,1")]
    public int Bounces { get; set; } = 3;

    /// <summary>
    /// Threads that a bake may use; 0 is one for every core. A bake while the game runs (<see cref="Relight"/>) takes time from its frames: with fewer threads it
    /// takes longer and leaves cores free for them. What is baked is the same.
    /// </summary>
    [Export(Range = "0,256,1")]
    public int MaxThreads { get; set; }

    /// <summary>
    /// Whether the bounce follows the sun of a day and night cycle, a few probes in each frame, on all cores. What it needs for that is only in memory, so the probes are
    /// baked when the scene loads.
    /// </summary>
    [Export]
    public bool Relight { get; set; }

    /// <summary>With <see cref="Relight"/>: rays kept of every probe, at about 16 bytes for each that hits something.</summary>
    [Export(Range = "8,64,1")]
    public int RelightRays { get; set; } = 32;

    /// <summary>With <see cref="Relight"/>: probes lit again in a frame.</summary>
    [Export(Range = "64,65536,1")]
    public int RelightProbesPerFrame { get; set; } = 1024;

    /// <summary>Probes traced again in a frame after something near them has changed.</summary>
    [Export(Range = "1,65536,1")]
    public int RebakeProbesPerFrame { get; set; } = 64;
}
