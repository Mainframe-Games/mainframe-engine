using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// The document that draws <see cref="UiMarker3D"/>s on a screen <see cref="UiLayer"/> (G11.4, ADR 0254): every marker of
/// its camera's viewport is one row of the <c>markers</c> data model (<c>data-for="m : markers"</c>), so a hundred
/// nameplates are one document with no per-marker documents, model names or created elements. Each frame, just before
/// the layer's context updates, it projects the markers, applies distance fade and scale, clamps waypoints to the
/// edge and casts up to <see cref="OcclusionRaysPerFrame"/> occlusion rays round robin. When a row's content changes
/// (markers added or removed, text, kind, value, visibility, edge state) or every <see cref="ContentRefreshSeconds"/>,
/// it sorts the rows (nearer on top) and dirties the model; on other frames it only moves the row elements RmlUi
/// generated (their <c>transform</c> and <c>opacity</c>), which skips re-evaluating every row's data views. Rows hold the
/// markers' own strings, so a steady frame allocates nothing.
/// </summary>
/// <remarks>
/// Row members: <c>x</c>, <c>y</c> (layer pixels), <c>scale</c>, <c>opacity</c>, <c>visible</c>, <c>edge</c>,
/// <c>angle</c> (degrees), <c>distance</c> (m), <c>kind</c>, <c>text</c>, <c>subtext</c>, <c>value</c>, <c>icon</c>.
/// <see cref="UiDocument.Source"/> defaults to the engine's <see cref="DefaultSource"/> (four kinds); a game copies it
/// or points <c>Source</c> at its own document with a <c>markers</c> model.
/// </remarks>
[EditorIcon("map-pin", Family = EditorIconFamily.Ui)]
public class UiMarkerHost : UiDocument
{
    /// <summary>The engine's marker document.</summary>
    public const string DefaultSource = "Assets/UI/markers/markers.rml";

    /// <summary>The data model's name.</summary>
    public const string ModelName = "markers";

    private const string HostGroup = "__ui_marker_hosts";

    private readonly List<UiMarker3D> _markers = [];
    private readonly MarkerRows _rows;

    public UiMarkerHost()
    {
        Source = DefaultSource;
        _rows = new MarkerRows(View);
    }

    /// <summary>The camera markers are projected with; empty = the active camera of the layer's viewport.</summary>
    [Export(NodeType = typeof(Camera3D))]
    public NodePath Camera { get; set; }

    /// <summary>Nearer markers draw on top of farther ones.</summary>
    [Export]
    public bool SortByDistance { get; set; } = true;

    /// <summary>At most this many occlusion rays per frame, shared round robin by the markers with <see cref="MarkerOcclusion.Physics"/>.</summary>
    [Export(Range = "1,256,1")]
    public int OcclusionRaysPerFrame { get; set; } = 16;

    /// <summary>Seconds an occluded marker takes to fade out (and back in), so a ray flickering through foliage does not blink it.</summary>
    [Export]
    public float OcclusionFadeSeconds { get; set; } = 0.15f;

    /// <summary>
    /// How often the rows are rebuilt and re-sorted although no content changed, so distances shown in text and the
    /// draw order follow a moving camera (0 = every frame).
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float ContentRefreshSeconds { get; set; } = 0.1f;

    /// <summary>The markers drawn as rows in the last frame (element-mode markers included).</summary>
    public IReadOnlyList<UiMarker3D> Markers => _markers;

    /// <summary>How many times the rows were rebuilt and the model dirtied (tests, the overlay).</summary>
    internal int Rebuilds => _rows.Rebuilds;

    /// <summary>The rows as last written (tests, debugging).</summary>
    internal IReadOnlyList<MarkerRow> Rows => _rows.Rows;

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        AddToGroup(HostGroup);
    }

    protected override void OnExitTree()
    {
        RemoveFromGroup(HostGroup);
        base.OnExitTree();
    }

    protected override void OnReady()
    {
        base.OnReady();
        if (Layer is not null)
            _rows.Bind();
    }

    internal override void PrepareFrame()
    {
        base.PrepareFrame();
        if (!_rows.IsBound || Layer?.Context is not { } context || Tree is not { } tree)
            return;
        var camera = Camera.IsEmpty ? GetViewport()?.ViewCamera : GetNodeOrNull<Camera3D>(Camera);
        Update(tree, camera, new Vector2(context.Width, context.Height), context.DensityIndependentPixelRatio, tree.ProcessDeltaTime);
    }

    /// <summary>One frame of projection for a layer of <paramref name="layerSize"/> pixels (also called by tests).</summary>
    internal void Update(SceneTree tree, IViewCamera? camera, Vector2 layerSize, float dpRatio, float delta)
    {
        _markers.Clear();
        _rows.Markers.Clear();
        var all = tree.GetNodesInGroup(UiMarker3D.Group);
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i] is not UiMarker3D marker || !Owns(marker, camera))
                continue;
            if (camera?.Viewport is null)
            {
                marker.SetShown(false);
            }
            else if (marker.IsVisibleInTree())
            {
                _markers.Add(marker);
                marker.Item.Read();
                if (!marker.HasTarget)
                    _rows.Markers.Add(marker.Item);
            }
        }

        // The markers that move an element are placed as the others, but have no row.
        for (var i = 0; i < _markers.Count; i++)
        {
            if (_markers[i].HasTarget)
                _rows.Placed.Add(_markers[i].Item);
        }

        _rows.Update(camera, layerSize, dpRatio, delta, new MarkerBoard
        {
            SortByDistance = SortByDistance,
            OcclusionRaysPerFrame = OcclusionRaysPerFrame,
            OcclusionFadeSeconds = OcclusionFadeSeconds,
            ContentRefreshSeconds = ContentRefreshSeconds,
        });
        for (var i = 0; i < _markers.Count; i++)
        {
            var (marker, item) = (_markers[i], _markers[i].Item);
            marker.SetShown(item.Row.Visible && !item.IsOccluded);
            if (marker.HasTarget && marker.GetNodeOrNull<UiDocument>(marker.TargetDocument) is { IsLoaded: true } document)
                MarkerRows.Move(document.View.FindLive(marker.TargetElementId), item.Row with { Opacity = item.Row.Visible ? item.Row.Opacity : 0f });
        }
    }

    // Unclaimed markers belong to the first host whose camera shares their viewport.
    private bool Owns(UiMarker3D marker, IViewCamera? camera)
    {
        if (!marker.Host.IsEmpty)
            return ReferenceEquals(marker.GetNodeOrNull(marker.Host), this);
        var viewport = camera?.Viewport ?? GetViewport();
        if (!ReferenceEquals(marker.GetViewport(), viewport))
            return false;
        var hosts = Tree!.GetNodesInGroup(HostGroup);
        for (var i = 0; i < hosts.Count; i++)
            if (hosts[i] is UiMarkerHost host)
            {
                var hostViewport = (host.Camera.IsEmpty ? null : host.GetNodeOrNull<Camera3D>(host.Camera)?.GetViewport()) ?? host.GetViewport();
                if (ReferenceEquals(hostViewport, viewport))
                    return ReferenceEquals(host, this);
            }

        return false;
    }
}
