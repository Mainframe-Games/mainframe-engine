using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The 2D camera where an entity is: what <see cref="Camera2D"/> is for a node (docs/2d/sprites-of-entities.md#camera). With a <see cref="LocalTransform2D"/> it moves layer 0 of
/// the tree's root viewport, unless that has a <see cref="Camera2D"/>. Of several, the one with the highest <see cref="Priority"/> is used.
/// </summary>
[Component]
public struct CameraView2D()
{
    /// <summary>2 shows the world twice as large.</summary>
    public Vector2 Zoom = Vector2.One;

    /// <summary>Moves the view, in canvas units: to shake it. It is not smoothed and goes over the limits.</summary>
    public Vector2 Offset;

    /// <summary>The top left corner of what may be seen.</summary>
    public Vector2 LimitMin = new(-10_000_000f);

    /// <summary>The bottom right corner of what may be seen.</summary>
    public Vector2 LimitMax = new(10_000_000f);

    /// <summary>The smoothing slows down before the limits, instead of the view stopping at them.</summary>
    public bool LimitSmoothed;

    /// <summary>How fast the view follows the entity; 0 is at once. About 5 is soft.</summary>
    public float Smoothing;

    /// <summary>How fast the view turns with the entity while <see cref="Rotates"/>; 0 is at once.</summary>
    public float RotationSmoothing;

    /// <summary>Whether the view turns with the entity.</summary>
    public bool Rotates;

    /// <summary>What part of the view the entity is at.</summary>
    public Camera2DAnchorMode AnchorMode = Camera2DAnchorMode.DragCenter;

    /// <summary>The entity moves freely between the left and right margins before the view follows.</summary>
    public bool DragHorizontal;

    /// <summary>The entity moves freely between the top and bottom margins before the view follows.</summary>
    public bool DragVertical;

    /// <summary>The left and top margins, from 0 in the middle to 1 at the edge.</summary>
    public Vector2 DragMin = new(0.2f);

    /// <summary>The right and bottom margins, from 0 in the middle to 1 at the edge.</summary>
    public Vector2 DragMax = new(0.2f);

    /// <summary>False: the camera is not looked through.</summary>
    public bool Enabled = true;

    /// <summary>The camera with the highest is used; among equals the one that was in use, else any.</summary>
    public int Priority;

    /// <summary>The settings of a node.</summary>
    /// <param name="node">The node.</param>
    public static CameraView2D From(Camera2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new CameraView2D
        {
            Zoom = node.Zoom,
            Offset = node.Offset,
            LimitMin = node.LimitEnabled ? new Vector2(node.LimitLeft, node.LimitTop) : new CameraView2D().LimitMin,
            LimitMax = node.LimitEnabled ? new Vector2(node.LimitRight, node.LimitBottom) : new CameraView2D().LimitMax,
            LimitSmoothed = node.LimitSmoothed,
            Smoothing = node.PositionSmoothingEnabled ? node.PositionSmoothingSpeed : 0f,
            RotationSmoothing = node.RotationSmoothingEnabled ? node.RotationSmoothingSpeed : 0f,
            Rotates = !node.IgnoreRotation,
            AnchorMode = node.AnchorMode,
            DragHorizontal = node.DragHorizontalEnabled,
            DragVertical = node.DragVerticalEnabled,
            DragMin = new Vector2(node.DragLeftMargin, node.DragTopMargin),
            DragMax = new Vector2(node.DragRightMargin, node.DragBottomMargin),
        };
    }
}

/// <summary>
/// What the canvas of a tree's root viewport shows, as a world resource: a system takes it as <c>Res&lt;CanvasView&gt;</c>, to aim with the mouse or to know what is on the
/// screen. From the last frame, with a <see cref="CameraView2D"/>, a <see cref="Camera2D"/> or neither.
/// </summary>
public struct CanvasView
{
    /// <summary>From layer 0 of the canvas to the window, in the coordinates of <see cref="InputState.MousePosition"/>.</summary>
    public Transform2D ToWindow { readonly get; internal set; }

    /// <summary>The size of the view on the layers that stay on the screen, in canvas units. Their top left corner is 0, 0.</summary>
    public Vector2 ScreenSize { readonly get; internal set; }

    /// <summary>The part of layer 0 that is seen; around it when the view is turned.</summary>
    public Rect2 Seen { readonly get; internal set; }

    /// <summary>The place on layer 0 at a place in the window.</summary>
    /// <param name="point">Such as <see cref="InputState.MousePosition"/>.</param>
    public readonly Vector2 ToCanvas(Vector2 point) => ToWindow.AffineInverse().TransformPoint(point);
}
