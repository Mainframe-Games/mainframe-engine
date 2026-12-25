using System.Numerics;

namespace MainframeEngine.DevTools;

/// <summary>
/// What a tool draws itself, such as the arrangement of a song, shown in its documents by a <see cref="ToolView"/>. The helpers take dp and draw in pixels, so that text is sharp on
/// every display.
/// </summary>
internal abstract class ToolCanvas : CanvasDrawing
{
    private static Font? s_font;

    /// <summary>Pixels of the framebuffer per dp.</summary>
    public float PixelScale { get; set; } = 1f;

    /// <summary>Its size in dp.</summary>
    public Vector2 ViewSize { get; set; } = new(800f, 300f);

    /// <summary>The font of the tools' documents.</summary>
    protected static Font TextFont => s_font ??= Font.FromData(ContentFiles.ReadAllBytes(ContentPaths.Resolve("Assets/UI/fonts/LatoLatin-Regular.ttf")));

    protected void Box(float x, float y, float width, float height, Vector4 color)
    {
        if (width > 0f && height > 0f)
            DrawRect(new Rect2(x * PixelScale, y * PixelScale, width * PixelScale, height * PixelScale), color);
    }

    // Four boxes centred on the edges, as an unfilled DrawRect covers them: that one makes a polyline, which allocates, and clips and notes are outlined every frame.
    protected void Outline(float x, float y, float width, float height, Vector4 color, float line = 1f)
    {
        if (width <= 0f || height <= 0f)
            return;
        var half = line * 0.5f;
        if (line >= width || line >= height)
        {
            Box(x - half, y - half, width + line, height + line, color);
            return;
        }

        Box(x - half, y - half, width + line, line, color);
        Box(x - half, y + height - half, width + line, line, color);
        Box(x - half, y + half, line, height - line, color);
        Box(x + width - half, y + half, line, height - line, color);
    }

    protected void Line(float x0, float y0, float x1, float y1, Vector4 color, float width = 1f) =>
        DrawLine(new Vector2(x0, y0) * PixelScale, new Vector2(x1, y1) * PixelScale, color, width * PixelScale);

    /// <param name="text">One line.</param>
    /// <param name="x">Its left.</param>
    /// <param name="baseline">What its letters stand on.</param>
    /// <param name="size">The height of the font.</param>
    /// <param name="color">sRGB.</param>
    protected void Text(string text, float x, float baseline, float size, Vector4 color) =>
        DrawString(TextFont, new Vector2(MathF.Round(x * PixelScale), MathF.Round(baseline * PixelScale)), text, fontSize: (int)MathF.Round(size * PixelScale), modulate: color);

    protected static Vector4 Rgb(int r, int g, int b, float a = 1f) => new(r / 255f, g / 255f, b / 255f, a);

    protected static Vector4 WithAlpha(Vector4 color, float alpha) => color with { W = alpha };
}
