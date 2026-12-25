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

/// <summary>A text broken into lines and placed around its origin, in pixels with Y down: again only when the text, the layout or the locale changes.</summary>
internal sealed class LabelBlock
{
    private static Font? _defaultFont;
    private readonly List<string> _lines = [];
    private string? _text;
    private LabelLayout _layout;
    private string? _locale;
    private int _fallbacks = -1;
    private Font _font = null!;
    private Vector2 _corner;
    private float _width;
    private float _lineHeight;

    /// <summary>The lines as last laid out.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>Lays <paramref name="text"/> out, unless it is as before.</summary>
    /// <returns>Whether it is new.</returns>
    public bool Update(string text, in LabelLayout layout)
    {
        var fallbacks = LocaleFallbackFonts.Current;
        var locale = Localization.Tr.CurrentLocale;
        if (_fallbacks == fallbacks.Count && ReferenceEquals(_locale, locale) && string.Equals(_text, text, StringComparison.Ordinal) && _layout == layout)
            return false;
        (_text, _layout, _locale, _fallbacks) = (text, layout, locale, fallbacks.Count);
        _lines.Clear();
        if (text.Length == 0)
            return true;

        var font = _font = layout.Font ?? (_defaultFont ??= Font.FromData(ContentFiles.ReadAllBytes(ContentPaths.Resolve(Label3D.DefaultFontPath))));
        if (layout.Uppercase)
            text = text.ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        TextLayout.BreakLines(font, text, layout.FontSize, layout.Width, layout.Autowrap, _lines, fallbacks);

        // The block: the widest line (or Width when wrapping), the lines' height with their spacing.
        _width = 0f;
        foreach (var line in _lines)
            _width = MathF.Max(_width, font.MeasureLine(line, layout.FontSize, fallbacks));
        if (layout.Autowrap != AutowrapMode.Off && layout.Width > 0f)
            _width = layout.Width;
        _lineHeight = font.GetHeight(layout.FontSize);
        var height = _lines.Count * _lineHeight + Math.Max(0, _lines.Count - 1) * layout.LineSpacing;
        _corner = new Vector2(
            layout.HorizontalAlignment switch
            {
                HorizontalAlignment.Center => -MathF.Round(_width / 2),
                HorizontalAlignment.Right => -_width,
                _ => 0f,
            },
            layout.VerticalAlignment switch
            {
                VerticalAlignment.Center => -MathF.Round(height / 2),
                VerticalAlignment.Bottom => -height,
                _ => 0f,
            }) + layout.Offset;
        return true;
    }

    /// <summary>The glyphs of all lines, as an outline or, with <paramref name="outlineSize"/> 0, as the text itself.</summary>
    public void Place(int outlineSize, Vector2 shift, List<GlyphQuad> quads)
    {
        var fallbacks = LocaleFallbackFonts.Current;
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (line.Length == 0)
                continue;
            var width = _font.MeasureLine(line, _layout.FontSize, fallbacks);
            var x = _layout.HorizontalAlignment switch
            {
                HorizontalAlignment.Center => MathF.Round((_width - width) / 2),
                HorizontalAlignment.Right => _width - width,
                _ => 0f,
            };
            var baseline = new Vector2(_corner.X + x, _corner.Y + i * (_lineHeight + _layout.LineSpacing) + _font.GetAscent(_layout.FontSize)) + shift;
            _font.Layout(line, baseline, _layout.FontSize, outlineSize, quads, fallbacks);
        }
    }
}

/// <summary>The glyph quads of one label in the 3D world, of a <see cref="Label3D"/> or of an entity with a <see cref="Ecs.TextLabel"/>.</summary>
internal sealed class LabelRun
{
    private readonly LabelBlock _block = new();
    private readonly List<GlyphQuad> _quads = [];
    private TextGlyph[] _glyphs = [];
    private int _count;

    /// <summary>The quads, in world units, outline glyphs first.</summary>
    public ReadOnlySpan<TextGlyph> Glyphs => new(_glyphs, 0, _count);

    /// <summary>The bounds of <see cref="Glyphs"/>; empty without any.</summary>
    public Aabb Bounds { get; private set; }

    /// <summary>The lines as last laid out.</summary>
    public IReadOnlyList<string> Lines => _block.Lines;

    /// <summary>Goes up whenever <see cref="Glyphs"/> change.</summary>
    public int Version { get; private set; }

    /// <summary>The renderer's part, owned by <see cref="Text3DRenderer"/>.</summary>
    public Text3DRenderer.LabelState? State;

    /// <summary>Lays <paramref name="text"/> out, unless it is as before.</summary>
    /// <returns>Whether the glyphs are new.</returns>
    public bool Update(string text, in LabelLayout layout)
    {
        // The offset is +Y up like Sprite3D's.
        if (!_block.Update(text, layout with { Offset = layout.Offset * new Vector2(1f, -1f) }))
            return false;
        _count = 0;
        Version++;
        var bounds = Aabb.Empty;
        if (layout.OutlineSize > 0)
            Add(layout.PixelSize, layout.OutlineSize, ref bounds);
        Add(layout.PixelSize, 0, ref bounds);
        Bounds = bounds.IsEmpty ? default : bounds;
        return true;
    }

    // The lines once, as an outline or as the text itself.
    private void Add(float pixelSize, int outlineSize, ref Aabb bounds)
    {
        _quads.Clear();
        _block.Place(outlineSize, Vector2.Zero, _quads);
        if (_glyphs.Length < _count + _quads.Count)
            Array.Resize(ref _glyphs, Math.Max(_glyphs.Length * 2, _count + _quads.Count));
        var atlas = 1f / Font.AtlasPageSize;
        foreach (var quad in _quads)
        {
            var r = quad.Rect;
            var s = quad.Source;
            // Pixel Y down → label space Y up (x0, bottom, x1, top); UVs top-left (u0, v0) to bottom-right (u1, v1).
            var rect = new Vector4(r.Position.X, -r.End.Y, r.End.X, -r.Position.Y) * pixelSize;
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
