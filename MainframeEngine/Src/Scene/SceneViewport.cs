using System.Numerics;
namespace MainframeEngine;

/// <summary>
/// Godot's <c>Viewport</c>: the tree root (and, later, sub-viewports for editor views). Holds a
/// <see cref="MainframeEngine.World3D"/> and a <see cref="MainframeEngine.World2D"/>, the active cameras and
/// the input-handled flag.
/// </summary>
/// <remarks>
/// Named <c>SceneViewport</c> rather than Godot's <c>Viewport</c> because the renderer uses
/// <c>Silk.NET.Vulkan.Viewport</c> unqualified throughout the <c>MainframeEngine</c> namespace (see the Godot-names ADR in memory/decisions).
/// </remarks>
[EditorIcon("device-desktop")]
public class SceneViewport : Node
{
    public SceneViewport()
        : this(isTreeRoot: false)
    {
    }

    internal SceneViewport(bool isTreeRoot)
    {
        IsTreeRoot = isTreeRoot;
    }

    /// <summary>
    /// Canvas space → viewport pixels for layer 0 of the canvas (Godot's <c>Viewport.canvas_transform</c>; the
    /// <see cref="Ecs.CameraView2D"/> in use sets it).
    /// </summary>
    public Transform2D CanvasTransform { get; set; } = Transform2D.Identity;

    // ── Size and content scale (Godot's Window content_scale_* for the root viewport) ──────────────────────────────

    /// <summary>How the root viewport's 2D content scales with the window (the root only; Godot's <c>content_scale_mode</c>).</summary>
    public ContentScaleMode ContentScaleMode { get; set; }

    public ContentScaleAspect ContentScaleAspect { get; set; } = ContentScaleAspect.Keep;

    /// <summary>The base size in canvas units (Godot's <c>display/window/size/viewport_width/height</c>).</summary>
    public Vector2 ContentScaleSize { get; set; }

    public float ContentScaleFactor { get; set; } = 1f;

    public ContentScaleStretch ContentScaleStretch { get; set; }

    /// <summary>The size of the viewport's target in pixels (the window framebuffer for the root).</summary>
    public Vector2 Size { get; private set; }

    /// <summary>The content scale result for <see cref="Size"/>.</summary>
    public ContentScaleResult ContentScaleResult { get; private set; }

    /// <summary>Canvas units → target pixels (Godot's stretch transform with the letterbox margin).</summary>
    public Transform2D StretchTransform { get; private set; } = Transform2D.Identity;

    /// <summary>The visible area in canvas units (Godot's <c>get_visible_rect</c>).</summary>
    public Rect2 GetVisibleRect() => new(Vector2.Zero, ContentScaleResult.VisibleSize);

    /// <summary>Target pixels per window point (the display's backing scale; the engine sets it for the root).</summary>
    public float PointScale { get; set; } = 1f;

    /// <summary>
    /// The pointer in this viewport's canvas units (Godot's <c>Viewport.get_mouse_position</c>): the window position in
    /// pixels through the inverse stretch transform. Meaningful for the root viewport.
    /// </summary>
    public Vector2 GetMousePosition() => StretchTransform.AffineInverse().TransformPoint(Input.MousePosition * PointScale);

    /// <summary>
    /// Raised when <see cref="Size"/> or the content scale changes (Godot's <c>Viewport.size_changed</c>): a window resize
    /// or a stretch change, once per change, with <see cref="GetVisibleRect"/> already updated. The engine sets the
    /// root's size before the frame's process, so handlers run before nodes process that frame.
    /// </summary>
    [Signal] public event Action? SizeChanged;

    /// <summary>
    /// Sets the target size and recomputes the content scale (the engine calls this for the root each frame); raises
    /// <see cref="SizeChanged"/> when either changed.
    /// </summary>
    public void SetSize(Vector2 pixels)
    {
        if (pixels == Size && _scaleKey == (ContentScaleMode, ContentScaleAspect, ContentScaleSize, ContentScaleFactor, ContentScaleStretch))
            return;
        Size = pixels;
        _scaleKey = (ContentScaleMode, ContentScaleAspect, ContentScaleSize, ContentScaleFactor, ContentScaleStretch);
        ContentScaleResult = ContentScale.Compute(pixels, ContentScaleMode, ContentScaleAspect, ContentScaleSize, ContentScaleFactor, ContentScaleStretch);
        StretchTransform = ContentScaleResult.StretchTransform;
        SizeChanged?.Invoke();
    }

    private (ContentScaleMode, ContentScaleAspect, Vector2, float, ContentScaleStretch) _scaleKey;

    /// <summary>True for <see cref="SceneTree.Root"/>.</summary>
    public bool IsTreeRoot { get; }

    /// <summary>The 3D world (render scenario) of this viewport.</summary>
    public World3D World3D { get; internal set; } = new();

    /// <summary>The 2D world of this viewport.</summary>
    public World2D World2D { get; } = new();

    /// <summary>
    /// Debug line batch drawn after this viewport's visuals and cleared every frame (physics shapes, gizmos). 2D
    /// producers draw in the z = 0 plane.
    /// </summary>
    public DebugLines DebugLines { get; } = new();

    /// <summary>
    /// Like <see cref="DebugLines"/> but drawn after them without depth testing, so the lines stay visible through
    /// geometry (editor gizmos, selection handles). Cleared every frame.
    /// </summary>
    public DebugLines OverlayLines { get; } = new();

    /// <summary>
    /// Editor gizmo shapes (pixel-wide anti-aliased lines, shaded solids, icons) drawn after the debug lines, depth-tested
    /// against the scene. Cleared every frame.
    /// </summary>
    public GizmoDrawList Gizmos { get; } = new();

    /// <summary>
    /// Like <see cref="Gizmos"/> but drawn last, without depth testing (the transform gizmo, scene icons). Cleared every
    /// frame.
    /// </summary>
    public GizmoDrawList OverlayGizmos { get; } = new();

    internal bool HasDebugVisuals => DebugLines.LineCount > 0 || OverlayLines.LineCount > 0 || Gizmos.VertexCount > 0
        || OverlayGizmos.VertexCount > 0;

    internal void ClearDebugVisuals()
    {
        DebugLines.Clear();
        OverlayLines.Clear();
        Gizmos.Clear();
        OverlayGizmos.Clear();
    }

    /// <summary>
    /// A camera that renders this viewport instead of the scene's (tools: the editor's own camera,
    /// which must not touch the scene's cameras or their <c>Current</c> flags). A <see cref="PerspectiveCamera"/>
    /// gets the view's aspect ratio each frame. Null (default) uses the scene's cameras.
    /// </summary>
    public ICamera? CameraOverride { get; set; }

    /// <summary>What the 3D world is seen through: the camera of an entity (<see cref="Ecs.CameraView"/>). Of the root viewport and of an <see cref="OffscreenView"/>.</summary>
    internal EntityCamera? ViewCamera { get; set; }

    /// <summary>The 2D camera of an entity (<see cref="Ecs.CameraView2D"/>) while it is the one in use; the root viewport's only.</summary>
    internal EntityCamera2D? EntityCamera2D { get; set; }

    /// <summary>What the entities show on this viewport's canvas; null for none. Of an <see cref="OffscreenView"/>; the root's are found by the canvas server.</summary>
    internal CanvasEntities? CanvasEntities { get; set; }

    /// <summary>True once a node handled the event being routed by <see cref="SceneTree.PushInput"/>.</summary>
    public bool IsInputHandled { get; private set; }

    /// <summary>Stops the current input event from reaching further nodes.</summary>
    public void SetInputAsHandled() => IsInputHandled = true;

    internal void BeginInput() => IsInputHandled = false;
}
