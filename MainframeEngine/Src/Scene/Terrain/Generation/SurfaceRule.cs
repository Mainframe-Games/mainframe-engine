using System.Numerics;

namespace MainframeEngine;

using DrawingColor = System.Drawing.Color;

/// <summary>
/// Where one kind of ground lies on a generated terrain: a splat layer, and what the land has to be like there. A <see cref="TerrainRecipe"/> has a list of them, each laid over
/// the ones before it. A rule without conditions lies everywhere, so the first one is the ground under the others.
/// </summary>
/// <remarks>
/// A condition is a range, <c>(from, to)</c>: it is not met at the first number, fully met at the second, and fades between them. With the larger number first it is met below.
/// (0, 0) is no condition.
/// </remarks>
[EditorIcon("layers")]
public sealed class SurfaceRule : Resource
{
    /// <summary>The splat layer: the index in <see cref="TerrainSplatMaterial3D.Layers"/>.</summary>
    [Export(Range = "0,11,1")]
    public int Layer { get; set; }

    /// <summary>How much of the ground it covers where every condition is met.</summary>
    [Export(Range = "0,1,0.01")]
    public float Amount { get; set; } = 1f;

    /// <summary>How steep the ground is, in degrees. (36, 44) is met from 36° up, and fully at 44°.</summary>
    [ExportGroup("Conditions")]
    [Export]
    public Vector2 Slope { get; set; }

    /// <summary>A second condition on the steepness, for ground between two slopes. (42, 36) is met below 42°, and fully at 36°.</summary>
    [Export]
    public Vector2 SlopeLimit { get; set; }

    /// <summary>How high the ground lies, in metres.</summary>
    [Export]
    public Vector2 Height { get; set; }

    /// <summary>A second condition on the height, for ground between two heights.</summary>
    [Export]
    public Vector2 HeightLimit { get; set; }

    /// <summary>How hollow the ground is over some metres: above 0 in a gully or at the foot of a slope, below 0 on a crest. 0.3 is a deep gully.</summary>
    [Export]
    public Vector2 Hollow { get; set; }

    /// <summary>The ridge map of <see cref="GullyErosion"/>: −1 in the bottom of a gully, 1 on the crest between two.</summary>
    [Export]
    public Vector2 Ridge { get; set; }

    /// <summary>How much soil the water and the slides laid down here, in metres. (0.5, 2) is met in fans and on valley floors.</summary>
    [Export]
    public Vector2 Deposit { get; set; }

    /// <summary>How much land drains through here, in square metres, looking up to 2 m around: a brook has some 50 000, a river a million.</summary>
    [Export]
    public Vector2 Flow { get; set; }

    /// <summary>How much the ground has to lie below a cliff, where stones come down: 0 no matter, 1 only there.</summary>
    [Export(Range = "0,1,0.01")]
    public float BelowCliffs { get; set; }

    /// <summary>How far from the foot of the cliff the stones roll.</summary>
    [Export(Range = "1,256,1")]
    public float CliffMeters { get; set; } = 40f;

    /// <summary>With more than 0, it lies only in patches of about this many metres.</summary>
    [ExportGroup("Patches")]
    [Export(Range = "0,4096,1")]
    public float PatchMeters { get; set; }

    /// <summary>The share of the land that the patches cover, roughly.</summary>
    [Export(Range = "0,1,0.01")]
    public float PatchShare { get; set; } = 0.5f;

    /// <summary>How ragged its edge is: 0 follows the shape of the land smoothly, 1 breaks it into tongues and islands.</summary>
    [Export(Range = "0,1,0.01")]
    public float Ragged { get; set; } = 0.6f;

    /// <summary>What <c>mfe terrain render</c> paints it with. A game does not see it.</summary>
    [ExportGroup("Preview")]
    [Export]
    public DrawingColor PreviewColor { get; set; } = DrawingColor.Gray;
}
