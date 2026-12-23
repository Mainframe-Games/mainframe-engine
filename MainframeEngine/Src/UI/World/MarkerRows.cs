using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>One row of the <c>markers</c> data model.</summary>
internal readonly record struct MarkerRow(float X, float Y, float Scale, float Opacity, bool Visible, bool Edge, float Angle,
    float Distance, string Kind, string Text, string Subtext, float Value, string Icon);

/// <summary>What a marker shows and where, of a <see cref="UiMarker3D"/> or of an entity with a <see cref="UiMarker"/>.</summary>
internal struct MarkerLook()
{
    public string Kind = "";
    public string Text = "";
    public string Subtext = "";
    public string Icon = "";
    public float Value;

    /// <summary>The point it is at.</summary>
    public Vector3 Point;

    public Vector2 ScreenOffset;
    public float MaxDistance;
    public float FadeDistance;
    public bool ScaleWithDistance;
    public float ReferenceDistance;
    public float MinScale;
    public MarkerOffscreen Offscreen;
    public float EdgeMargin;
    public MarkerOcclusion Occlusion;
    public uint OcclusionMask;
}

/// <summary>A marker between frames.</summary>
internal abstract class Marker
{
    public MarkerLook Look = new();

    /// <summary>This frame's row, also of a marker that takes none.</summary>
    public MarkerRow Row;

    public bool IsOnScreen;

    /// <summary>What its last ray said.</summary>
    public bool IsOccluded;

    /// <summary>1 visible, 0 hidden; eased toward the last ray's answer.</summary>
    public float OcclusionAlpha = 1f;

    /// <summary>The update that last saw it.</summary>
    public int Stamp;

    /// <summary>Whether something hides <see cref="MarkerLook.Point"/> from <paramref name="eye"/>, other than what the marker belongs to.</summary>
    public abstract bool IsHidden(PhysicsDirectSpaceState3D space, Vector3 eye);
}

/// <summary>
/// Places markers on the screen and keeps the rows of a document with a <c>markers</c> model (ADR 0254), for a <see cref="UiMarkerHost"/> and for a page with a
/// <see cref="MarkerBoard"/>. When a row's content changes, it sorts the rows and dirties the model; on other frames it only moves the elements RmlUi made of them.
/// </summary>
internal sealed class MarkerRows(UiView view)
{
    private static readonly RmlStructType<MarkerRow> RowType = new RmlStructType<MarkerRow>()
        .Member("x", static r => r.X)
        .Member("y", static r => r.Y)
        .Member("scale", static r => r.Scale)
        .Member("opacity", static r => r.Opacity)
        .Member("visible", static r => r.Visible)
        .Member("edge", static r => r.Edge)
        .Member("angle", static r => r.Angle)
        .Member("distance", static r => r.Distance)
        .Member("kind", static r => r.Kind)
        .Member("text", static r => r.Text)
        .Member("subtext", static r => r.Subtext)
        .Member("value", static r => r.Value)
        .Member("icon", static r => r.Icon);

    // Farther rows first: RmlUi draws later siblings on top.
    private readonly struct FarthestFirst : IComparer<Marker>
    {
        public int Compare(Marker? a, Marker? b) => b!.Row.Distance.CompareTo(a!.Row.Distance);
    }

    private readonly List<MarkerRow> _rows = [];
    private readonly List<Marker> _shown = []; // the marker of each row
    private float _sinceRefresh = float.PositiveInfinity;
    private int _stamp;
    private RmlDataModel? _model;
    private int _nextRay;

    /// <summary>The markers with a row, for the next <see cref="Update"/>.</summary>
    public List<Marker> Markers { get; } = [];

    /// <summary>Markers that are placed but have no row; empty after <see cref="Update"/>.</summary>
    public List<Marker> Placed { get; } = [];

    /// <summary>The rows as last written.</summary>
    public IReadOnlyList<MarkerRow> Rows => _rows;

    /// <summary>How many times the model was dirtied.</summary>
    public int Rebuilds { get; private set; }

    public bool IsBound => _model is not null;

    /// <summary>Gives the document its model, before it loads.</summary>
    public void Bind() => _model = view.CreateDataModel(UiMarkerHost.ModelName).BindList(UiMarkerHost.ModelName, _rows, RowType);

    /// <summary>One frame, for a layer of <paramref name="layerSize"/> pixels.</summary>
    public void Update(IViewCamera? camera, Vector2 layerSize, float dpRatio, float delta, in MarkerBoard board)
    {
        _sinceRefresh += delta;
        _stamp++;
        if (camera?.Viewport is not { } viewport)
        {
            Placed.Clear();
            if (_rows.Count > 0)
            {
                _rows.Clear();
                _shown.Clear();
                _model!.Dirty(UiMarkerHost.ModelName);
            }

            return;
        }

        // Those without a row go through the same steps, after the others.
        var withRow = Markers.Count;
        Markers.AddRange(Placed);
        Placed.Clear();
        Vector2 size = viewport.Size;
        if (!(size.X > 0 && size.Y > 0))
            size = layerSize;
        var render = camera.SyncRenderCamera(size.X / size.Y);
        if (viewport.World3D.DirectSpaceState is { } space)
            Look(space, render.Position, board.OcclusionRaysPerFrame);
        var fadeStep = board.OcclusionFadeSeconds > 0f ? delta / board.OcclusionFadeSeconds : 1f;
        foreach (var marker in Markers)
        {
            marker.Stamp = _stamp;
            if (marker.Look.Occlusion != MarkerOcclusion.Physics)
                (marker.IsOccluded, marker.OcclusionAlpha) = (false, 1f);
            else
                marker.OcclusionAlpha = Math.Clamp(marker.OcclusionAlpha + (marker.IsOccluded ? -fadeStep : fadeStep), 0f, 1f);
            Place(marker, render, camera.Near, size, layerSize, dpRatio);
        }

        Markers.RemoveRange(withRow, Markers.Count - withRow);
        if (_sinceRefresh >= board.ContentRefreshSeconds || HaveChanged() || !MoveElements())
            Rebuild(board.SortByDistance);
    }

    // Rays round robin over the markers that want them.
    private void Look(PhysicsDirectSpaceState3D space, Vector3 eye, int most)
    {
        var rays = 0;
        var count = Markers.Count;
        for (var n = 0; n < count && rays < most; n++)
        {
            var marker = Markers[(_nextRay + n) % count];
            if (marker.Look.Occlusion != MarkerOcclusion.Physics)
                continue;
            marker.IsOccluded = marker.IsHidden(space, eye);
            rays++;
            if (n + 1 == count || rays == most)
                _nextRay = (_nextRay + n + 1) % Math.Max(1, count);
        }
    }

    private static void Place(Marker marker, ICamera camera, float near, Vector2 viewportSize, Vector2 layerSize, float dpRatio)
    {
        ref readonly var look = ref marker.Look;
        var eye = camera.Position;
        var distance = Vector3.Distance(eye, look.Point);
        var inRange = look.MaxDistance <= 0f || distance <= look.MaxDistance;
        var fade = look.MaxDistance > 0f && look.FadeDistance > 0f ? Math.Clamp((look.MaxDistance - distance) / look.FadeDistance, 0f, 1f) : 1f;
        var scale = look.ScaleWithDistance && distance > look.ReferenceDistance ? Math.Clamp(look.ReferenceDistance / distance, look.MinScale, 1f) : 1f;

        var center = layerSize * 0.5f;
        var behind = Vector3.Dot(camera.Forward, look.Point - eye) < near;
        var pixel = Camera3D.Project(camera.ViewMatrix * camera.ProjectionMatrix, look.Point, viewportSize) * (layerSize / viewportSize) + look.ScreenOffset * dpRatio;
        var onScreen = !behind && pixel.X >= 0 && pixel.Y >= 0 && pixel.X <= layerSize.X && pixel.Y <= layerSize.Y;
        var edge = false;
        var direction = pixel - center;
        if (behind)
            direction = -direction; // the projection mirrors points behind the camera through the centre
        if (direction.LengthSquared() < 1e-6f)
            direction = new Vector2(0f, 1f);
        if (!onScreen && look.Offscreen == MarkerOffscreen.ClampToEdge)
        {
            var half = Vector2.Max(center - new Vector2(look.EdgeMargin * dpRatio), Vector2.One);
            var t = MathF.Min(half.X / MathF.Max(MathF.Abs(direction.X), 1e-6f), half.Y / MathF.Max(MathF.Abs(direction.Y), 1e-6f));
            pixel = center + direction * t;
            edge = true;
        }

        marker.IsOnScreen = onScreen;
        marker.Row = new MarkerRow(pixel.X, pixel.Y, scale, fade * marker.OcclusionAlpha, inRange && (onScreen || edge) && marker.OcclusionAlpha > 0f, edge,
            MathF.Atan2(direction.Y, direction.X) * (180f / MathF.PI), distance, look.Kind, look.Text, look.Subtext, look.Value, look.Icon);
    }

    // Rows in order (farthest first), the model dirtied: RmlUi re-evaluates every row's views on its next update.
    private void Rebuild(bool sort)
    {
        Rebuilds++;
        _sinceRefresh = 0f;
        _rows.Clear();
        _shown.Clear();
        _shown.AddRange(Markers);
        if (sort && _shown.Count > 1)
            NoAllocSort.Sort(_shown, default(FarthestFirst));
        foreach (var marker in _shown)
            _rows.Add(marker.Row);
        _model!.Dirty(UiMarkerHost.ModelName);
    }

    // Whether the rows are of other markers, or anything shown other than position, scale and opacity changed since the last rebuild.
    private bool HaveChanged()
    {
        if (Markers.Count != _shown.Count)
            return true;
        for (var r = 0; r < _shown.Count; r++)
        {
            if (_shown[r].Stamp != _stamp)
                return true;
            var (now, bound) = (_shown[r].Row, _rows[r]);
            if (now.Visible != bound.Visible || now.Edge != bound.Edge || now.Value != bound.Value || now.Kind != bound.Kind || now.Text != bound.Text
                || now.Subtext != bound.Subtext || now.Icon != bound.Icon || (now.Edge && MathF.Abs(now.Angle - bound.Angle) > 2f))
                return true;
        }

        return false;
    }

    // Moves the generated row elements to this frame's positions; false when the document's rows are not as expected.
    private bool MoveElements()
    {
        if (_shown.Count == 0)
            return true;
        if (!view.IsLoaded)
            return false;
        var first = view.Document.QuerySelector(".marker");
        if (first.IsNull)
            return false;
        var parent = first.Parent;
        // RmlUi keeps the data-for template (hidden) after the rows it generated.
        if (parent.ChildCount < _shown.Count + 1)
            return false;
        for (var r = 0; r < _shown.Count; r++)
        {
            var element = parent.GetChild(r);
            if (element.IsNull)
                return false;
            Move(element, _shown[r].Row);
            _rows[r] = _shown[r].Row; // the model reads current values when it is next dirtied
        }

        return true;
    }

    /// <summary>Puts <paramref name="element"/> where <paramref name="row"/> is, formatted on the stack.</summary>
    public static void Move(RmlElement element, in MarkerRow row)
    {
        if (element.IsNull)
            return;
        Span<char> buffer = stackalloc char[96];
        var written = 0;
        Append(buffer, ref written, "translate(");
        Append(buffer, ref written, row.X);
        Append(buffer, ref written, "px, ");
        Append(buffer, ref written, row.Y);
        Append(buffer, ref written, "px) scale(");
        Append(buffer, ref written, row.Scale);
        Append(buffer, ref written, ")");
        element.SetProperty("transform", buffer[..written]);
        written = 0;
        Append(buffer, ref written, row.Opacity);
        element.SetProperty("opacity", buffer[..written]);
    }

    private static void Append(Span<char> buffer, ref int written, ReadOnlySpan<char> text)
    {
        text.CopyTo(buffer[written..]);
        written += text.Length;
    }

    private static void Append(Span<char> buffer, ref int written, float value)
    {
        value.TryFormat(buffer[written..], out var n, "0.##", System.Globalization.CultureInfo.InvariantCulture);
        written += n;
    }
}
