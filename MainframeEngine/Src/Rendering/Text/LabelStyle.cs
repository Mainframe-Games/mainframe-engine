using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// What the labels of entities share (<see cref="Ecs.TextLabel"/>): the font, the outline and how they stand in the world. Without a <see cref="Font"/> it is
/// the engine's Lato Latin. A label on the 2D canvas is in pixels and uses the groups Text, Outline, Shadow and Block.
/// </summary>
[EditorIcon("letter-t", Family = EditorIconFamily.Resource)]
public sealed class LabelStyle : Resource
{
    /// <summary>The font used when <see cref="Font"/> is null.</summary>
    public const string DefaultFontPath = "Assets/UI/fonts/LatoLatin-Regular.ttf";

    /// <summary>The font; null uses <see cref="DefaultFontPath"/>.</summary>
    [ExportGroup("Text")]
    [Export] public Font? Font { get; set; }

    /// <summary>Glyph size in pixels (Godot's default 32).</summary>
    [Export(Range = "1,256,1")] public int FontSize { get; set => field = Math.Max(1, value); } = 32;

    /// <summary>World units per pixel (Godot's default 0.005).</summary>
    [Export(Range = "0.0001,1,0.0001")] public float PixelSize { get; set; } = 0.005f;

    /// <summary>Shows the text in upper case (Godot's <c>uppercase</c>; the current culture's rules).</summary>
    [Export] public bool Uppercase { get; set; }

    /// <summary>Outline thickness in pixels (Godot's default 12; 0 = none).</summary>
    [ExportGroup("Outline")]
    [Export(Range = "0,127,1")] public int OutlineSize { get; set => field = Math.Max(0, value); } = 12;

    /// <summary>The outline's colour (sRGB). The alpha of <see cref="Ecs.TextLabel.Color"/> fades it too; fully transparent draws none.</summary>
    [Export] public Color OutlineColor { get; set; } = new(0f, 0f, 0f);

    /// <summary>The colour of a shadow behind the text, on the 2D canvas only; the default draws none.</summary>
    [ExportGroup("Shadow")]
    [Export] public Color ShadowColor { get; set; } = Colors.Transparent;

    /// <summary>Where the shadow is from the text, in pixels with Y down.</summary>
    [Export] public Vector2 ShadowOffset { get; set; } = Vector2.One;

    /// <summary>The outline of the shadow, in pixels.</summary>
    [Export(Range = "0,64,1")] public int ShadowOutlineSize { get; set => field = Math.Max(0, value); }

    /// <summary>Where the line sits across the node: its left edge, centre or right edge on it (Fill = Left).</summary>
    [ExportGroup("Block")]
    [Export] public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Center;

    /// <summary>Where the line (the font's height) sits against the node.</summary>
    [Export] public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Center;

    /// <summary>The width in pixels that <see cref="Autowrap"/> wraps in and the lines align across (Godot's default 500).</summary>
    [Export(Range = "0,4096,1")] public float Width { get; set => field = MathF.Max(0f, value); } = 500f;

    /// <summary>How lines wider than <see cref="Width"/> break (Godot's <c>autowrap_mode</c>; off by default).</summary>
    [Export] public AutowrapMode Autowrap { get; set; }

    /// <summary>Extra pixels between lines (Godot's <c>line_spacing</c>).</summary>
    [Export(Range = "-64,256,1")] public float LineSpacing { get; set; }

    /// <summary>Moves the text in its plane, in pixels: +Y is up in the world and down on the 2D canvas.</summary>
    [Export] public Vector2 Offset { get; set; }

    /// <summary>Faces the camera (as <see cref="Ecs.FacesCamera"/> does a mesh).</summary>
    [ExportGroup("Drawing")]
    [Export] public BillboardMode Billboard { get; set; }

    /// <summary>
    /// Keeps the label's size on screen constant (Godot's <c>fixed_size</c>): one label pixel is one framebuffer pixel
    /// at any distance, for name tags and debug text. Scaled on the CPU like the billboard, per view.
    /// </summary>
    [Export] public bool FixedSize { get; set; }

    /// <summary>Draws over geometry in front of it (Godot's <c>no_depth_test</c>; <see cref="StandardMaterial3D.NoDepthTest"/>).</summary>
    [Export] public bool NoDepthTest { get; set; }

    /// <summary>The glyphs' hard edges write depth, and are sorted with opaque geometry; the default blends them. They cast no shadows.</summary>
    [Export] public SpriteAlphaCut AlphaCut { get; set; }

    /// <summary>The back shows the text too, mirrored.</summary>
    [Export] public bool DoubleSided { get; set; } = true;

    /// <summary>The text's draw order among transparent surfaces (Godot's <c>render_priority</c>, default 0).</summary>
    [Export(Range = "-128,127,1")] public int TextRenderPriority { get; set; }

    /// <summary>
    /// The outline's draw order among transparent surfaces (Godot's default −1). The text draws at 0, so it lands on its
    /// outline. 
    /// </summary>
    [Export(Range = "-128,127,1")] public int OutlineRenderPriority { get; set; } = -1;

    /// <summary>
    /// Divides the text's colour by the view's exposure (manual × the world's × auto exposure; ADR 0257), so a sign keeps
    /// its authored brightness while the camera adapts. The tonemap (ACES) still applies. Off by default (Godot tonemaps
    /// labels).
    /// </summary>
    [Export] public bool IgnoreExposure { get; set; }

    /// <summary>
    /// The style of <paramref name="node"/> for an entity where the node is. The box that the node aligns its text in becomes part of the <see cref="Offset"/>, for the text it has now.
    /// </summary>
    /// <param name="node">The node.</param>
    public static LabelStyle From(Label2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var size = node.Size;
        return new LabelStyle
        {
            Font = node.Font,
            FontSize = node.FontSize,
            OutlineSize = node.OutlineSize,
            OutlineColor = node.OutlineColor,
            ShadowColor = node.ShadowColor,
            ShadowOffset = node.ShadowOffset,
            ShadowOutlineSize = node.ShadowOutlineSize,
            HorizontalAlignment = node.HorizontalAlignment,
            VerticalAlignment = node.VerticalAlignment,
            Width = node.Width,
            Autowrap = node.Autowrap,
            LineSpacing = node.LineSpacing,
            Offset = new Vector2(
                node.HorizontalAlignment switch { HorizontalAlignment.Center => MathF.Floor(size.X / 2f), HorizontalAlignment.Right => size.X, _ => 0f },
                node.VerticalAlignment switch { VerticalAlignment.Center => MathF.Floor(size.Y / 2f), VerticalAlignment.Bottom => size.Y, _ => 0f }),
        };
    }

    internal LabelLayout Layout => new()
    {
        Font = Font,
        FontSize = FontSize,
        PixelSize = PixelSize,
        OutlineSize = OutlineColor.A > 0f ? OutlineSize : 0,
        HorizontalAlignment = HorizontalAlignment,
        VerticalAlignment = VerticalAlignment,
        Width = Width,
        Autowrap = Autowrap,
        LineSpacing = LineSpacing,
        Uppercase = Uppercase,
        Offset = Offset,
    };
}

/// <summary>How text in 3D (<see cref="LabelStyle"/>) treats the alpha of its glyphs.</summary>
public enum SpriteAlphaCut : byte
{
    /// <summary>Alpha blended, sorted back to front.</summary>
    Disabled,

    /// <summary>Alpha tested at 0.5: opaque pass, casts cutout-free shadows.</summary>
    Discard,
}
