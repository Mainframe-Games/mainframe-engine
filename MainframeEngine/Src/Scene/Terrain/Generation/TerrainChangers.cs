using System.Numerics;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>Steps in the rock: flat shelves with steep faces between them, as in a canyon of layered stone.</summary>
public sealed class Terraces : TerrainChanger
{
    /// <summary>From one shelf to the next.</summary>
    [Export(Range = "0.5,512,0.5")]
    public float StepMeters { get; set; } = 24f;

    /// <summary>0 leaves the slope as it is, 1 makes shelves and faces of it.</summary>
    [Export(Range = "0,1,0.01")]
    public float Sharpness { get; set; } = 0.7f;

    /// <summary>How far the layers go up and down over the land, in metres.</summary>
    [Export(Range = "0,256,0.5")]
    public float TiltMeters { get; set; } = 10f;

    /// <inheritdoc/>
    protected override float Change(float height, float x, float z, uint seed)
    {
        var step = Math.Max(StepMeters, 0.01f);
        var tilt = TiltMeters * Noise(x * (1f / 900f), z * (1f / 900f), seed);
        var layer = (height + tilt) / step;
        var below = MathF.Floor(layer);
        var hard = 0.6f + 0.4f * Pair(Hash((int)below, 0, seed)).X; // some layers are harder than others
        var within = Smooth(0.5f - 0.5f * (1f - 0.8f * hard), 0.5f + 0.5f * (1f - 0.8f * hard), layer - below);
        return Lerp(height, (below + within) * step - tilt, Math.Clamp(Sharpness, 0f, 1f));
    }
}

/// <summary>
/// An island: around <see cref="Center"/> the land stays, and beyond <see cref="RadiusMeters"/> it goes down to the bed of the sea. The shore is at height 0.
/// </summary>
public sealed class IslandShape : TerrainChanger
{
    /// <summary>The middle of the island in the world: x and z.</summary>
    [Export]
    public Vector2 Center { get; set; } = new(1024f, 1024f);

    /// <summary>From the middle to the shore, roughly.</summary>
    [Export(Range = "10,16384,1")]
    public float RadiusMeters { get; set; } = 780f;

    /// <summary>How much the shore wanders in and out, as a share of the radius.</summary>
    [Export(Range = "0,1,0.01")]
    public float Raggedness { get; set; } = 0.35f;

    /// <summary>How wide the flat land behind the shore is.</summary>
    [Export(Range = "1,2048,1")]
    public float CoastMeters { get; set; } = 260f;

    /// <summary>How deep the sea gets.</summary>
    [Export(Range = "0,1024,1")]
    public float SeaDepthMeters { get; set; } = 40f;

    /// <inheritdoc/>
    protected override float Change(float height, float x, float z, uint seed)
    {
        var radius = Math.Max(RadiusMeters, 1f);
        var (dx, dz) = (x - Center.X, z - Center.Y);
        var scale = 1.1f / radius;
        var wander = Noise(x * scale, z * scale, seed) + 0.45f * Noise(x * scale * 2.3f, z * scale * 2.3f, seed + 1) + 0.2f * Noise(x * scale * 5.1f, z * scale * 5.1f, seed + 2);
        var inland = radius * (1f + Raggedness * wander) - MathF.Sqrt(dx * dx + dz * dz);
        var coast = Math.Max(CoastMeters, 1f);
        if (inland >= 0f)
        {
            var beach = Math.Min(inland, 60f) * 0.05f; // 1 in 20, as sand lies
            return beach + Math.Max(height, 0f) * Smooth(0f, coast, inland - 0.12f * coast);
        }

        var away = -inland / coast;
        return -SeaDepthMeters * away / (0.6f + away); // shallow for a while, then deep
    }
}
