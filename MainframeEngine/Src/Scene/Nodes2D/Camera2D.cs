using System.Numerics;

namespace MainframeEngine;

/// <summary>Where a <see cref="Camera2D"/>'s position sits on screen (Godot's <c>Camera2D.AnchorMode</c>).</summary>
public enum Camera2DAnchorMode : byte
{
    FixedTopLeft,
    DragCenter,
}

/// <summary>When a <see cref="Camera2D"/> updates its scroll (Godot's <c>Camera2D.Camera2DProcessCallback</c>).</summary>
public enum Camera2DProcessCallback : byte
{
    Physics,
    Idle,
}

/// <summary>
/// The 2D camera (Godot 4.7's <c>Camera2D</c>, ported): while current it sets its viewport's
/// <see cref="SceneViewport.CanvasTransform"/> — position (centred with <see cref="Camera2DAnchorMode.DragCenter"/>),
/// <see cref="Zoom"/> (2 = twice as close), <see cref="Offset"/>, limits, drag margins and position smoothing behave as in
/// Godot, including when the scroll updates: every process step (subclasses call <c>base.OnProcess</c> first, as Godot's
/// internal process runs before the script's), on transform changes without smoothing, and on every
/// <see cref="Zoom"/>/<see cref="Offset"/> set (which keeps the smoothed position). Also the ortho camera 3D visuals are
/// drawn with when the viewport has no <see cref="Camera3D"/>.
/// </summary>
[EditorIcon("camera")]
public class Camera2D : Node2D, ICurrentCamera
{
    private const float DefaultLimit = 10000000;

    private readonly OrthographicCamera _camera = new() { Forward = Vector3.UnitZ, Up = -Vector3.UnitY };
    private bool _current;
    private Vector2 _zoom = Vector2.One;
    private Vector2 _zoomScale = Vector2.One;
    private Vector2 _offset;
    private CameraScroll2D _scroll = new();

    public Camera2D()
    {
        SetNotifyTransform(true);
    }

    /// <summary>Renders the viewport (Godot's <c>is_current</c>/<c>make_current</c>).</summary>
    [Export]
    public bool Current
    {
        get => _current;
        set
        {
            if (_current == value)
                return;
            _current = value;
            if (value && GetViewport() is { } viewport)
            {
                viewport.MakeCurrent(this);
                UpdateScroll();
            }
        }
    }

    /// <summary>Godot's <c>enabled</c>: a camera entering a viewport without a current camera becomes current.</summary>
    [Export]
    public bool Enabled { get; set; } = true;

    [Export]
    public Camera2DAnchorMode AnchorMode { get; set; } = Camera2DAnchorMode.DragCenter;

    [Export]
    public bool IgnoreRotation { get; set; } = true;

    [Export]
    public Camera2DProcessCallback ProcessCallback { get; set; } = Camera2DProcessCallback.Idle;

    /// <summary>Godot's zoom: 2 shows the world twice as large. Setting it updates the scroll and keeps the smoothed position.</summary>
    [Export]
    public Vector2 Zoom
    {
        get => _zoom;
        set
        {
            if (MathF.Abs(value.X) < 0.00001f || MathF.Abs(value.Y) < 0.00001f)
                throw new ArgumentException("Zoom level must be different from 0 (can be negative).", nameof(value));
            _zoom = value;
            _zoomScale = Vector2.One / value;
            var old = _scroll.Smoothed;
            UpdateScroll();
            _scroll.Smoothed = old;
        }
    }

    /// <summary>Screen offset in canvas units (shakes). Setting it updates the scroll and keeps the smoothed position.</summary>
    [Export]
    public Vector2 Offset
    {
        get => _offset;
        set
        {
            _offset = value;
            var old = _scroll.Smoothed;
            UpdateScroll();
            _scroll.Smoothed = old;
        }
    }

    [Export]
    public bool LimitEnabled { get; set; } = true;

    [Export]
    public float LimitLeft { get; set; } = -DefaultLimit;

    [Export]
    public float LimitTop { get; set; } = -DefaultLimit;

    [Export]
    public float LimitRight { get; set; } = DefaultLimit;

    [Export]
    public float LimitBottom { get; set; } = DefaultLimit;

    [Export]
    public bool LimitSmoothed { get; set; }

    [Export]
    public bool PositionSmoothingEnabled { get; set; }

    [Export]
    public float PositionSmoothingSpeed { get; set; } = 5f;

    [Export]
    public bool RotationSmoothingEnabled { get; set; }

    [Export]
    public float RotationSmoothingSpeed { get; set; } = 5f;

    [Export]
    public bool DragHorizontalEnabled { get; set; }

    [Export]
    public bool DragVerticalEnabled { get; set; }

    [Export]
    public float DragLeftMargin { get; set; } = 0.2f;

    [Export]
    public float DragTopMargin { get; set; } = 0.2f;

    [Export]
    public float DragRightMargin { get; set; } = 0.2f;

    [Export]
    public float DragBottomMargin { get; set; } = 0.2f;

    public float DragHorizontalOffset
    {
        get => _scroll.DragOffset.X;
        set
        {
            _scroll.DragOffset.X = value;
            _scroll.DragOffsetChangedX = true;
        }
    }

    public float DragVerticalOffset
    {
        get => _scroll.DragOffset.Y;
        set
        {
            _scroll.DragOffset.Y = value;
            _scroll.DragOffsetChangedY = true;
        }
    }

    /// <summary>Distance of the 3D ortho camera behind the z = 0 plane (content must lie within near/far of it).</summary>
    [Export]
    public float Distance { get; set; } = 500f;

    public ICamera RenderCamera => _camera;

    public void MakeCurrent() => Current = true;

    internal void ClearCurrentFlag() => _current = false;

    /// <summary>The centre of the screen in canvas space (Godot's <c>get_screen_center_position</c>).</summary>
    public Vector2 GetScreenCenterPosition() => _scroll.Center;

    public float GetScreenRotation() => _scroll.Angle;

    /// <summary>Snaps the smoothed position to the target (Godot's <c>reset_smoothing</c>).</summary>
    public void ResetSmoothing()
    {
        _scroll.Arrive();
        UpdateScroll();
    }

    public void ForceUpdateScroll() => UpdateScroll();

    /// <summary>Copies the screen centre, the visible size and the zoom into the wrapped 3D ortho camera.</summary>
    public ICamera SyncRenderCamera(Vector2 viewportSize)
    {
        var visible = GetViewport()?.GetVisibleRect().Size is { X: > 0 } v ? v : viewportSize;
        _camera.Position = new Vector3(_scroll.Center, -Distance);
        _camera.Size = visible;
        _camera.Zoom = _zoomScale.X;
        return _camera;
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        GetViewport()?.AddCamera(this);
        if (Enabled && GetViewport() is { ActiveCamera2D: null })
            MakeCurrent();
        _scroll.Start();
        UpdateScroll();
    }

    protected override void OnExitTree()
    {
        GetViewport()?.RemoveCamera(this);
        base.OnExitTree();
    }

    /// <summary>Godot's <c>NOTIFICATION_INTERNAL_PROCESS</c>: subclasses overriding this call the base first.</summary>
    protected override void OnProcess(in GameTime gameTime)
    {
        _processDelta = gameTime.DeltaTime;
        if (ProcessCallback == Camera2DProcessCallback.Idle)
            UpdateScroll();
    }

    protected override void OnPhysicsProcess(float delta)
    {
        _physicsDelta = delta;
        if (ProcessCallback == Camera2DProcessCallback.Physics)
            UpdateScroll();
    }

    protected override void OnTransformChanged()
    {
        if (!PositionSmoothingEnabled)
            UpdateScroll();
    }

    private float _processDelta, _physicsDelta;

    /// <summary>Godot's <c>_update_scroll</c>: the current camera writes the viewport's canvas transform.</summary>
    private void UpdateScroll()
    {
        if (!IsInsideTree || !_current || GetViewport() is not { } viewport)
            return;
        if (Tree is { EditMode: true })
            return; // the editor's view drives an edited scene's canvas, as in Godot's editor
        var delta = ProcessCallback == Camera2DProcessCallback.Physics ? _physicsDelta : _processDelta;
        viewport.CanvasTransform = _scroll.Update(Ecs.CameraView2D.From(this), GlobalPosition, GlobalRotation, viewport.GetVisibleRect().Size, delta);
    }
}
