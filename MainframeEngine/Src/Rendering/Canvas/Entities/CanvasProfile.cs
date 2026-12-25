using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// How the 2D canvas of a game of systems looks: a tint, and what a <see cref="CanvasEnvironment"/> node has. It is the <see cref="SceneEnvironment.Canvas"/> of the world's
/// <see cref="SceneEnvironment"/>, read every frame (docs/2d/sprites-of-entities.md#the-look-of-the-canvas).
/// </summary>
[EditorIcon("brightness-half", Family = EditorIconFamily.Space2D)]
public sealed class CanvasProfile : Resource
{
    /// <summary>Multiplied into everything on layer 0, before the lights: a dark blue is night.</summary>
    [Export]
    public Color Modulate { get; set; } = new(1f, 1f, 1f);

    /// <summary>Turns the post-processing on or off.</summary>
    [Export]
    public bool Enabled { get; set; } = true;

    /// <summary>Canvas layers up to this number are post-processed (Godot's <c>background_canvas_max_layer</c>).</summary>
    [Export]
    public int MaxLayer { get; set; }

    [ExportGroup("Glow")]
    [Export(Range = "0,4,0.01")]
    public float GlowIntensity { get; set; }

    /// <summary>Gamma-space luma where glow starts (pixels above it bloom).</summary>
    [Export(Range = "0,1,0.01")]
    public float GlowThreshold { get; set; } = 0.8f;

    [Export(Range = "0,1,0.01")]
    public float GlowSoftKnee { get; set; } = 0.5f;

    /// <summary>Weight of each wider glow level: higher spreads the glow further.</summary>
    [Export(Range = "0,1,0.01")]
    public float GlowSpread { get; set; } = 0.7f;

    [ExportGroup("Adjustments")]
    [Export(Range = "0,4,0.01")]
    public float Brightness { get; set; } = 1f;

    [Export(Range = "0,4,0.01")]
    public float Contrast { get; set; } = 1f;

    [Export(Range = "0,4,0.01")]
    public float Saturation { get; set; } = 1f;

    /// <summary>Raises the shadows, per channel (0 = none).</summary>
    [Export]
    public Vector3 Lift { get; set; }

    /// <summary>Midtone power, per channel (1 = none, above 1 brightens).</summary>
    [Export]
    public Vector3 Gamma { get; set; } = Vector3.One;

    /// <summary>Scales the highlights, per channel (1 = none).</summary>
    [Export]
    public Vector3 Gain { get; set; } = Vector3.One;

    /// <summary>Multiplies the colour by <c>rgb</c> with strength <c>a</c>.</summary>
    [Export]
    public Vector4 Tint { get; set; } = new(1f, 1f, 1f, 0f);

    [ExportGroup("Vignette")]
    [Export(Range = "0,1,0.01")]
    public float VignetteStrength { get; set; }

    [Export(Range = "0,1,0.01")]
    public float VignetteRadius { get; set; } = 0.45f;

    [Export(Range = "0,1,0.01")]
    public float VignetteSoftness { get; set; } = 0.45f;

    [Export]
    public Vector3 VignetteColor { get; set; }

    [ExportGroup("Film")]
    [Export(Range = "0,0.5,0.001")]
    public float GrainAmount { get; set; }

    [Export(Range = "1,8,0.1")]
    public float GrainSize { get; set; } = 1.5f;

    [Export(Range = "0,0.02,0.0001")]
    public float ChromaticAberration { get; set; }

    /// <summary>The frame's settings as the renderer reads them.</summary>
    public CanvasPostSettings Settings => new()
    {
        Enabled = Enabled,
        MaxLayer = MaxLayer,
        GlowIntensity = GlowIntensity,
        GlowThreshold = GlowThreshold,
        GlowSoftKnee = GlowSoftKnee,
        GlowSpread = GlowSpread,
        Brightness = Brightness,
        Contrast = Contrast,
        Saturation = Saturation,
        Lift = Lift,
        Gamma = Gamma,
        Gain = Gain,
        Tint = Tint,
        VignetteStrength = VignetteStrength,
        VignetteRadius = VignetteRadius,
        VignetteSoftness = VignetteSoftness,
        VignetteColor = VignetteColor,
        GrainAmount = GrainAmount,
        GrainSize = GrainSize,
        ChromaticAberration = ChromaticAberration,
    };

    /// <summary>The settings of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static CanvasProfile From(CanvasEnvironment node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new CanvasProfile
        {
            Enabled = node.Enabled,
            MaxLayer = node.MaxLayer,
            GlowIntensity = node.GlowIntensity,
            GlowThreshold = node.GlowThreshold,
            GlowSoftKnee = node.GlowSoftKnee,
            GlowSpread = node.GlowSpread,
            Brightness = node.Brightness,
            Contrast = node.Contrast,
            Saturation = node.Saturation,
            Lift = node.Lift,
            Gamma = node.Gamma,
            Gain = node.Gain,
            Tint = node.Tint,
            VignetteStrength = node.VignetteStrength,
            VignetteRadius = node.VignetteRadius,
            VignetteSoftness = node.VignetteSoftness,
            VignetteColor = node.VignetteColor,
            GrainAmount = node.GrainAmount,
            GrainSize = node.GrainSize,
            ChromaticAberration = node.ChromaticAberration,
        };
    }
}
