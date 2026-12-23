using System.Numerics;

namespace MainframeEngine;

/// <summary>One glyph quad of a label in the 3D world (ADR 0258), in label space.</summary>
/// <param name="Rect">x0, y0 (bottom), x1, y1 (top) in world units, +Y up.</param>
/// <param name="Uv">u0, v0 (top-left), u1, v1 (bottom-right) in the atlas page.</param>
/// <param name="Page">The font atlas page.</param>
/// <param name="Outline">An outline glyph (drawn in the outline colour).</param>
internal readonly record struct TextGlyph(Vector4 Rect, Vector4 Uv, Texture2D Page, bool Outline);

/// <summary>What decides where the glyphs of a label go.</summary>
internal readonly record struct LabelLayout
{
    /// <summary>Null is <see cref="Label3D.DefaultFontPath"/>.</summary>
    public Font? Font { get; init; }

    public int FontSize { get; init; }

    public float PixelSize { get; init; }

    /// <summary>0 for no outline glyphs.</summary>
    public int OutlineSize { get; init; }

    public HorizontalAlignment HorizontalAlignment { get; init; }

    public VerticalAlignment VerticalAlignment { get; init; }

    public float Width { get; init; }

    public AutowrapMode Autowrap { get; init; }

    public float LineSpacing { get; init; }

    public bool Uppercase { get; init; }

    public Vector2 Offset { get; init; }
}

/// <summary>
/// The glyph quads of one label, of a <see cref="Label3D"/> or of an entity with a <see cref="Ecs.TextLabel"/>: laid out again only when the text, the
/// layout or the locale changes.
/// </summary>
internal sealed class LabelRun
{
    private static Font? _defaultFont;
    private readonly List<GlyphQuad> _quads = [];
    private readonly List<string> _lines = [];
    private string? _text;
    private LabelLayout _layout;
    private string? _locale;
    private int _fallbacks = -1;
    private TextGlyph[] _glyphs = [];
    private int _count;

    /// <summary>The quads, in world units, outline glyphs first.</summary>
    public ReadOnlySpan<TextGlyph> Glyphs => new(_glyphs, 0, _count);

    /// <summary>The bounds of <see cref="Glyphs"/>; empty without any.</summary>
    public Aabb Bounds { get; private set; }

    /// <summary>The lines as last laid out.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>Goes up whenever <see cref="Glyphs"/> change.</summary>
    public int Version { get; private set; }

    /// <summary>The renderer's part, owned by <see cref="Text3DRenderer"/>.</summary>
    public Text3DRenderer.LabelState? State;

    /// <summary>Lays <paramref name="text"/> out, unless it is as before.</summary>
    /// <returns>Whether the glyphs are new.</returns>
    public bool Update(string text, in LabelLayout layout)
    {
        var fallbacks = LocaleFallbackFonts.Current;
        var locale = Localization.Tr.CurrentLocale;
        if (_fallbacks == fallbacks.Count && ReferenceEquals(_locale, locale) && string.Equals(_text, text, StringComparison.Ordinal) && _layout == layout)
            return false;
        (_text, _layout, _locale, _fallbacks) = (text, layout, locale, fallbacks.Count);
        _lines.Clear();
        _count = 0;
        Bounds = default;
        Version++;
        if (text.Length == 0)
            return true;

        var font = layout.Font ?? (_defaultFont ??= Font.FromData(ContentFiles.ReadAllBytes(ContentPaths.Resolve(Label3D.DefaultFontPath))));
        if (layout.Uppercase)
            text = text.ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        TextLayout.BreakLines(font, text, layout.FontSize, layout.Width, layout.Autowrap, _lines, fallbacks);

        // The block: the widest line (or Width when wrapping), the lines' height with their spacing.
        var blockWidth = 0f;
        foreach (var line in _lines)
            blockWidth = MathF.Max(blockWidth, font.MeasureLine(line, layout.FontSize, fallbacks));
        if (layout.Autowrap != AutowrapMode.Off && layout.Width > 0f)
            blockWidth = layout.Width;
        var lineHeight = font.GetHeight(layout.FontSize);
        var blockHeight = _lines.Count * lineHeight + Math.Max(0, _lines.Count - 1) * layout.LineSpacing;
        var corner = new Vector2(
            layout.HorizontalAlignment switch
            {
                HorizontalAlignment.Center => -MathF.Round(blockWidth / 2),
                HorizontalAlignment.Right => -blockWidth,
                _ => 0f,
            },
            layout.VerticalAlignment switch
            {
                VerticalAlignment.Center => -MathF.Round(blockHeight / 2),
                VerticalAlignment.Bottom => -blockHeight,
                _ => 0f,
            });

        var bounds = Aabb.Empty;
        if (layout.OutlineSize > 0)
            Add(font, layout, corner, lineHeight, blockWidth, fallbacks, layout.OutlineSize, ref bounds);
        Add(font, layout, corner, lineHeight, blockWidth, fallbacks, 0, ref bounds);
        Bounds = bounds.IsEmpty ? default : bounds;
        return true;
    }

    // The lines once, as an outline or as the text itself.
    private void Add(Font font, in LabelLayout layout, Vector2 corner, float lineHeight, float blockWidth, IReadOnlyList<Font> fallbacks, int outlineSize, ref Aabb bounds)
    {
        _quads.Clear();
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (line.Length == 0)
                continue;
            var width = font.MeasureLine(line, layout.FontSize, fallbacks);
            var x = layout.HorizontalAlignment switch
            {
                HorizontalAlignment.Center => MathF.Round((blockWidth - width) / 2),
                HorizontalAlignment.Right => blockWidth - width,
                _ => 0f,
            };
            // Pixels, Y down from the label; the offset is +Y up like Sprite3D's.
            var baseline = new Vector2(corner.X + x + layout.Offset.X, corner.Y + i * (lineHeight + layout.LineSpacing) + font.GetAscent(layout.FontSize) - layout.Offset.Y);
            font.Layout(line, baseline, layout.FontSize, outlineSize, _quads, fallbacks);
        }

        if (_glyphs.Length < _count + _quads.Count)
            Array.Resize(ref _glyphs, Math.Max(_glyphs.Length * 2, _count + _quads.Count));
        var atlas = 1f / Font.AtlasPageSize;
        foreach (var quad in _quads)
        {
            var r = quad.Rect;
            var s = quad.Source;
            // Pixel Y down → label space Y up (x0, bottom, x1, top); UVs top-left (u0, v0) to bottom-right (u1, v1).
            var rect = new Vector4(r.Position.X, -r.End.Y, r.End.X, -r.Position.Y) * layout.PixelSize;
            bounds = bounds.Merge(new Aabb(new Vector3(rect.X, rect.Y, 0), new Vector3(rect.Z, rect.W, 0)));
            _glyphs[_count++] = new TextGlyph(rect, new Vector4(s.Position.X, s.Position.Y, s.End.X, s.End.Y) * atlas, quad.Page, outlineSize > 0);
        }

        _quads.Clear();
    }
}

/// <summary>How a label is drawn, besides its glyphs.</summary>
internal struct LabelLook
{
    /// <summary>Linear.</summary>
    public Vector4 Color;

    /// <summary>Linear.</summary>
    public Vector4 OutlineColor;

    public BillboardMode Billboard;

    /// <summary>Of a label with a constant size on the screen, else 0.</summary>
    public float FixedPixelSize;

    public int Priority;
    public int OutlinePriority;
    public uint ObjectId;
    public bool NoDepthTest;
    public bool Cutout;
    public bool DoubleSided;
    public bool IgnoreExposure;
}
