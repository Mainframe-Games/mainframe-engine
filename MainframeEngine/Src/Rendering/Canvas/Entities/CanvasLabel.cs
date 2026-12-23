using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;

namespace MainframeEngine;

/// <summary>The glyphs of the <see cref="TextLabel"/> of one entity on the 2D canvas, in the order of a <see cref="Label2D"/>: shadow, outline, text.</summary>
internal sealed class CanvasLabel
{
    private readonly LabelBlock _block = new();
    private readonly List<GlyphQuad> _quads = [];
    private TranslatedName _translated = new();
    private Look _look;

    private readonly record struct Look(Color Text, int OutlineSize, Color Outline, Color Shadow, Vector2 ShadowOffset, int ShadowOutlineSize);

    /// <summary>What is drawn; the alpha of the label is left to do.</summary>
    public CanvasDrawList List { get; } = new();

    public void Update(StringName text, string? instead, in Color color, LabelStyle style)
    {
        var look = new Look(color with { A = 1f }, style.OutlineSize, style.OutlineColor, style.ShadowColor, style.ShadowOffset, style.ShadowOutlineSize);
        if (!_block.Update(instead ?? _translated.Of(text), style.Layout) && look == _look)
            return;
        _look = look;
        List.Clear();
        if (look.Shadow.A > 0f)
        {
            if (look.ShadowOutlineSize > 0)
                Add(look.ShadowOutlineSize, look.ShadowOffset, look.Shadow);
            Add(0, look.ShadowOffset, look.Shadow);
        }

        if (look is { OutlineSize: > 0, Outline.A: > 0f })
            Add(look.OutlineSize, Vector2.Zero, look.Outline);
        Add(0, Vector2.Zero, look.Text);
    }

    private void Add(int outline, Vector2 shift, Vector4 color)
    {
        _quads.Clear();
        _block.Place(outline, shift, _quads);
        foreach (var quad in _quads)
            CanvasPrimitives.TextureRectRegion(List, quad.Page, quad.Rect, quad.Source, color, transpose: false);
        _quads.Clear();
    }
}
