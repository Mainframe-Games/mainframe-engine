using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// What the labels of entities share (<see cref="Ecs.TextLabel"/>): the font, the outline and how they stand in the world. The settings are those of
/// <see cref="Label3D"/>, with its defaults. A label on the 2D canvas is in pixels and uses the groups Text, Outline, Shadow and Block.
/// </summary>
[EditorIcon("letter-t", Family = EditorIconFamily.Resource)]
public sealed class LabelStyle : Resource
{
    /// <inheritdoc cref="Label3D.Font"/>
    [ExportGroup("Text")]
    [Export] public Font? Font { get; set; }

    /// <inheritdoc cref="Label3D.FontSize"/>
    [Export(Range = "1,256,1")] public int FontSize { get; set => field = Math.Max(1, value); } = 32;

    /// <inheritdoc cref="Label3D.PixelSize"/>
    [Export(Range = "0.0001,1,0.0001")] public float PixelSize { get; set; } = 0.005f;

    /// <inheritdoc cref="Label3D.Uppercase"/>
    [Export] public bool Uppercase { get; set; }

    /// <inheritdoc cref="Label3D.OutlineSize"/>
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

    /// <inheritdoc cref="Label3D.HorizontalAlignment"/>
    [ExportGroup("Block")]
    [Export] public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Center;

    /// <inheritdoc cref="Label3D.VerticalAlignment"/>
    [Export] public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Center;

    /// <inheritdoc cref="Label3D.Width"/>
    [Export(Range = "0,4096,1")] public float Width { get; set => field = MathF.Max(0f, value); } = 500f;

    /// <inheritdoc cref="Label3D.Autowrap"/>
    [Export] public AutowrapMode Autowrap { get; set; }

    /// <inheritdoc cref="Label3D.LineSpacing"/>
    [Export(Range = "-64,256,1")] public float LineSpacing { get; set; }

    /// <summary>Moves the text in its plane, in pixels: +Y is up in the world and down on the 2D canvas.</summary>
    [Export] public Vector2 Offset { get; set; }

    /// <inheritdoc cref="Label3D.Billboard"/>
    [ExportGroup("Drawing")]
    [Export] public BillboardMode Billboard { get; set; }

    /// <inheritdoc cref="Label3D.FixedSize"/>
    [Export] public bool FixedSize { get; set; }

    /// <inheritdoc cref="Label3D.NoDepthTest"/>
    [Export] public bool NoDepthTest { get; set; }

    /// <summary>The glyphs' hard edges write depth, and are sorted with opaque geometry; the default blends them. They cast no shadows.</summary>
    [Export] public SpriteAlphaCut AlphaCut { get; set; }

    /// <inheritdoc cref="Label3D.DoubleSided"/>
    [Export] public bool DoubleSided { get; set; } = true;

    /// <inheritdoc cref="Label3D.TextRenderPriority"/>
    [Export(Range = "-128,127,1")] public int TextRenderPriority { get; set; }

    /// <inheritdoc cref="Label3D.OutlineRenderPriority"/>
    [Export(Range = "-128,127,1")] public int OutlineRenderPriority { get; set; } = -1;

    /// <inheritdoc cref="Label3D.IgnoreExposure"/>
    [Export] public bool IgnoreExposure { get; set; }

    /// <summary>The style of <paramref name="node"/>. Its text and its colour belong to the entity.</summary>
    /// <param name="node">The node.</param>
    public static LabelStyle From(Label3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var outline = node.OutlineModulate;
        return new LabelStyle
        {
            Font = node.Font,
            FontSize = node.FontSize,
            PixelSize = node.PixelSize,
            Uppercase = node.Uppercase,
            OutlineSize = node.OutlineSize,
            OutlineColor = new Color(outline.R / 255f, outline.G / 255f, outline.B / 255f, outline.A / 255f),
            HorizontalAlignment = node.HorizontalAlignment,
            VerticalAlignment = node.VerticalAlignment,
            Width = node.Width,
            Autowrap = node.Autowrap,
            LineSpacing = node.LineSpacing,
            Offset = node.Offset,
            Billboard = node.Billboard,
            FixedSize = node.FixedSize,
            NoDepthTest = node.NoDepthTest,
            AlphaCut = node.AlphaCut,
            DoubleSided = node.DoubleSided,
            TextRenderPriority = node.TextRenderPriority,
            OutlineRenderPriority = node.OutlineRenderPriority,
            IgnoreExposure = node.IgnoreExposure,
        };
    }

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
