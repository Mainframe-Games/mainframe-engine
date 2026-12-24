using System.Numerics;

namespace MainframeEngine
{
    /// <summary>
    /// A drawing of shapes, textures and text that entities show with a <see cref="Ecs.Drawing"/>
    /// (docs/2d/sprites-of-entities.md#drawings). Call the <c>Draw</c> methods on a new one, or derive a class with <see cref="OnDraw"/>, whose exported properties a scene can hold.
    /// Many entities can show the same drawing.
    /// </summary>
    [EditorIcon("brush", Family = EditorIconFamily.Resource)]
    public class CanvasDrawing : Resource
    {
        private bool _stale;

        /// <summary>An empty drawing.</summary>
        public CanvasDrawing() => _stale = GetType() != typeof(CanvasDrawing);

        /// <summary>The space it takes, in its own coordinates.</summary>
        public Rect2 Bounds
        {
            get
            {
                EnsureDrawn();
                return List.Bounds;
            }
        }

        internal CanvasDrawList List { get; } = new();

        /// <summary><see cref="OnDraw"/> is still to run.</summary>
        internal bool IsStale => Volatile.Read(ref _stale);

        /// <summary>Takes everything away.</summary>
        public void Clear() => List.Clear();

        /// <summary>Has <see cref="OnDraw"/> draw it anew before it is shown again.</summary>
        public void QueueRedraw() => Volatile.Write(ref _stale, true);

        /// <summary>Draws it, when it is first shown and after <see cref="QueueRedraw"/>. Runs on the main thread, with the drawing empty.</summary>
        protected virtual void OnDraw()
        {
        }

        internal void EnsureDrawn()
        {
            if (!IsStale)
                return;
            Volatile.Write(ref _stale, false);
            List.Clear();
            OnDraw();
            List.DrawTransform = Transform2D.Identity;
        }

        /// <summary>Sets the transform of the commands drawn after it (Godot's <c>draw_set_transform</c>).</summary>
        public void DrawSetTransform(Vector2 position, float rotation = 0f, Vector2? scale = null) => List.DrawTransform = Transform2D.FromTrs(position, rotation, scale ?? Vector2.One);

        /// <summary>Sets the transform of the commands drawn after it (Godot's <c>draw_set_transform_matrix</c>).</summary>
        public void DrawSetTransformMatrix(Transform2D transform) => List.DrawTransform = transform;

        /// <summary>A filled or outlined rectangle (Godot's <c>draw_rect</c>; width −1 = a thin line outline).</summary>
        public void DrawRect(Rect2 rect, Vector4 color, bool filled = true, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Rect(List, rect, color, filled, width, antialiased);

        /// <summary>A filled or outlined circle (Godot's <c>draw_circle</c>: 64 segments).</summary>
        public void DrawCircle(Vector2 position, float radius, Vector4 color, bool filled = true, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Ellipse(List, position, radius, radius, color, filled, width, antialiased);

        /// <summary>A line (Godot's <c>draw_line</c>; width −1 = one pixel regardless of scale).</summary>
        public void DrawLine(Vector2 from, Vector2 to, Vector4 color, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Line(List, from, to, color, width, antialiased);

        /// <summary>Connected line segments (Godot's <c>draw_polyline</c>).</summary>
        public void DrawPolyline(ReadOnlySpan<Vector2> points, Vector4 color, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Polyline(List, points, [color], width, antialiased);

        /// <summary>Connected line segments with a colour per point (Godot's <c>draw_polyline_colors</c>).</summary>
        public void DrawPolylineColors(ReadOnlySpan<Vector2> points, ReadOnlySpan<Vector4> colors, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Polyline(List, points, colors, width, antialiased);

        /// <summary>An arc (Godot's <c>draw_arc</c>): <paramref name="pointCount"/> points from the start to the end angle.</summary>
        public void DrawArc(Vector2 center, float radius, float startAngle, float endAngle, int pointCount, Vector4 color, float width = -1f, bool antialiased = false) =>
            CanvasPrimitives.Arc(List, center, radius, radius, startAngle, endAngle, pointCount, color, width, antialiased);

        /// <summary>A filled polygon in one colour (Godot's <c>draw_colored_polygon</c>).</summary>
        public void DrawColoredPolygon(ReadOnlySpan<Vector2> points, Vector4 color, ReadOnlySpan<Vector2> uvs = default, Texture2D? texture = null) =>
            CanvasPrimitives.Polygon(List, points, [color], uvs, texture);

        /// <summary>A filled polygon with a colour per point (Godot's <c>draw_polygon</c>).</summary>
        public void DrawPolygon(ReadOnlySpan<Vector2> points, ReadOnlySpan<Vector4> colors, ReadOnlySpan<Vector2> uvs = default, Texture2D? texture = null) =>
            CanvasPrimitives.Polygon(List, points, colors, uvs, texture);

        /// <summary>Triangles with explicit indices (Godot's <c>RenderingServer.canvas_item_add_triangle_array</c>).</summary>
        public void DrawTriangles(ReadOnlySpan<Vector2> points, ReadOnlySpan<int> indices, ReadOnlySpan<Vector4> colors, ReadOnlySpan<Vector2> uvs = default, Texture2D? texture = null) =>
            CanvasPrimitives.Triangles(List, points, indices, colors, uvs, texture);

        /// <summary>A texture at its size with its top-left corner at <paramref name="position"/> (Godot's <c>draw_texture</c>).</summary>
        public void DrawTexture(Texture2D texture, Vector2 position, Vector4? modulate = null)
        {
            ArgumentNullException.ThrowIfNull(texture);
            CanvasPrimitives.TextureRect(List, texture, new Rect2(position, new Vector2(texture.Width, texture.Height)), modulate ?? Vector4.One, false);
        }

        /// <summary>A texture stretched (or tiled) over a rectangle (Godot's <c>draw_texture_rect</c>).</summary>
        public void DrawTextureRect(Texture2D texture, Rect2 rect, bool tile = false, Vector4? modulate = null, bool transpose = false)
        {
            ArgumentNullException.ThrowIfNull(texture);
            CanvasPrimitives.TextureRect(List, texture, rect, modulate ?? Vector4.One, tile, transpose);
        }

        /// <summary>A region of a texture over a rectangle (Godot's <c>draw_texture_rect_region</c>).</summary>
        public void DrawTextureRectRegion(Texture2D texture, Rect2 rect, Rect2 sourceRect, Vector4? modulate = null, bool transpose = false)
        {
            ArgumentNullException.ThrowIfNull(texture);
            CanvasPrimitives.TextureRectRegion(List, texture, rect, sourceRect, modulate ?? Vector4.One, transpose);
        }

        /// <summary>
        /// One line of text with its baseline starting at <paramref name="position"/> (Godot's <c>draw_string</c>): aligned in
        /// <paramref name="width"/> when it is positive.
        /// </summary>
        public void DrawString(Font font, Vector2 position, string text, HorizontalAlignment alignment = HorizontalAlignment.Left, float width = -1f, int fontSize = 16, Vector4? modulate = null)
        {
            ArgumentNullException.ThrowIfNull(font);
            font.Draw(List, position, text, alignment, width, fontSize, 0, modulate ?? Vector4.One);
        }

        /// <summary>The stroke around a line of text (Godot's <c>draw_string_outline</c>); draw the text over it.</summary>
        public void DrawStringOutline(
            Font font, Vector2 position, string text, HorizontalAlignment alignment = HorizontalAlignment.Left, float width = -1f, int fontSize = 16, int size = 1, Vector4? modulate = null)
        {
            ArgumentNullException.ThrowIfNull(font);
            if (size > 0)
                font.Draw(List, position, text, alignment, width, fontSize, size, modulate ?? Vector4.One);
        }
    }
}

namespace MainframeEngine.Ecs
{
    /// <summary>Shows a <see cref="CanvasDrawing"/> on the 2D canvas at an entity with a <see cref="LocalTransform2D"/> (docs/2d/sprites-of-entities.md#drawings).</summary>
    /// <param name="picture">The drawing, from <see cref="ResourceHandle.Of{T}"/>.</param>
    [Component]
    public struct Drawing(ResourceHandle<CanvasDrawing> picture)
    {
        /// <summary>What it shows.</summary>
        public ResourceHandle<CanvasDrawing> Picture = picture;

        /// <summary>Multiplied into the colours of the drawing; its alpha fades it.</summary>
        public Color Color = new(1f, 1f, 1f);

        /// <summary>False hides it.</summary>
        public bool Visible = true;

        /// <summary>No drawing yet.</summary>
        public Drawing()
            : this(default)
        {
        }
    }
}
