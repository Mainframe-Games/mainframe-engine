using System.Numerics;
using MainframeEngine;

namespace Demo;

public enum DemoShapeKind { Rect, Circle, Polygon }

/// <summary>A filled shape (optional vertical gradient and outline).</summary>
public sealed class DemoShape : CanvasDrawing
{
    [Export] public DemoShapeKind Kind { get; set; }

    [Export] public Vector2 Size { get; set; } = new(64, 64);

    [Export] public float Radius { get; set; } = 32f;

    [Export] public Vector2[] Points { get; set; } = [];

    [Export] public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>
    /// Bottom edge colour of a rectangle (Y is down). <see cref="Vector4.Zero"/> (the default) means no gradient: the
    /// rectangle is a flat fill of <see cref="Color"/>. Any other value draws a vertical gradient from <see cref="Color"/>.
    /// </summary>
    [Export] public Vector4 ColorBottom { get; set; }

    [Export] public Vector4 Outline { get; set; }

    [Export] public float OutlineWidth { get; set; }

    protected override void OnDraw()
    {
        switch (Kind)
        {
            case DemoShapeKind.Rect:
                var half = Size * 0.5f;
                Span<Vector4> colors = stackalloc Vector4[4];
                RectVertexColors(Color, ColorBottom, colors);
                DrawPolygon([-half, new Vector2(half.X, -half.Y), half, new Vector2(-half.X, half.Y)], colors);
                if (OutlineWidth > 0f)
                    DrawRect(new Rect2(-half, Size), Outline, filled: false, width: OutlineWidth, antialiased: true);
                break;
            case DemoShapeKind.Circle:
                DrawCircle(Vector2.Zero, Radius, Color, filled: true, width: -1f, antialiased: true);
                if (OutlineWidth > 0f)
                    DrawCircle(Vector2.Zero, Radius, Outline, filled: false, width: OutlineWidth, antialiased: true);
                break;
            case DemoShapeKind.Polygon when Points.Length >= 3:
                DrawColoredPolygon(Points, Color);
                if (OutlineWidth > 0f)
                    DrawPolyline([.. Points, Points[0]], Outline, OutlineWidth, antialiased: true);
                break;
        }
    }

    /// <summary>The four rectangle vertex colours (top-left, top-right, bottom-right, bottom-left): flat when <paramref name="bottom"/> is zero.</summary>
    public static void RectVertexColors(Vector4 top, Vector4 bottom, Span<Vector4> colors)
    {
        colors[0] = colors[1] = top;
        colors[2] = colors[3] = bottom == Vector4.Zero ? top : bottom;
    }
}
