using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A perspective camera node: looks along its <c>-Z</c> axis from its global position. The viewport renders
/// with its active camera (<see cref="SceneViewport.ActiveCamera3D"/>): the one marked <see cref="Current"/>,
/// or the first to enter. Wraps a <see cref="PerspectiveCamera"/> that the render server syncs each frame.
/// </summary>
[EditorIcon("video")]
public class Camera3D : Node3D, ICurrentCamera
{
    private readonly PerspectiveCamera _camera = new();
    private bool _current;

    /// <summary>Makes this the viewport's active camera (only one camera per viewport is current).</summary>
    [Export]
    public bool Current
    {
        get => _current;
        set
        {
            if (_current == value)
                return;
            _current = value;
            if (GetViewport() is not { } viewport)
                return;
            if (value)
                viewport.MakeCurrent(this);
            else
                viewport.ClearCurrent(this);
        }
    }

    /// <summary>Vertical field of view in degrees.</summary>
    [Export(Range = "1,179,0.1")]
    public float Fov
    {
        get => _camera.FieldOfView;
        set => _camera.FieldOfView = value;
    }

    [Export(Range = "0.001,10,0.001")]
    public float Near
    {
        get => _camera.Near;
        set => _camera.Near = value;
    }

    [Export(Range = "0.01,100000,0.01")]
    public float Far
    {
        get => _camera.Far;
        set => _camera.Far = value;
    }

    /// <summary>
    /// This camera's lens (Godot's <c>Camera3D.attributes</c>, ADR 0168): depth of field and film effects, replacing the
    /// world's <see cref="WorldEnvironment.CameraAttributes"/> while this is the root view's current camera.
    /// </summary>
    [Export]
    public CameraAttributesPractical? Attributes { get; set; }

    /// <summary>
    /// The highest shadow quality this camera's view renders with (issue #303; default <see cref="ShadowQuality.High"/>: the
    /// project's <see cref="RenderServer.ShadowQuality"/>). Lower it for a far or overview camera: while this camera's view
    /// draws the frame's shadows, the shadow system uses the lower of the two levels. Changing the level the shadow pass
    /// uses re-creates the maps whose size changes, once. <see cref="ShadowQuality.Off"/> is not allowed (the shadow
    /// system cannot be removed per view).
    /// </summary>
    [Export]
    public ShadowQuality ShadowQualityLimit
    {
        get;
        set => field = value is ShadowQuality.Low or ShadowQuality.Medium or ShadowQuality.High
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "A camera's shadow quality limit is Low, Medium or High.");
    } = ShadowQuality.High;

    /// <summary>True while this is the viewport's active camera.</summary>
    public bool IsActive => ReferenceEquals(GetViewport()?.ActiveCamera3D, this);

    /// <summary>The camera math as last synced by the renderer (position/forward/up/aspect).</summary>
    public ICamera RenderCamera => _camera;

    /// <summary>Makes this the active camera of its viewport.</summary>
    public void MakeCurrent() => Current = true;

    internal void ClearCurrentFlag() => _current = false;

    /// <summary>Copies the global transform and <paramref name="aspectRatio"/> into the wrapped camera.</summary>
    public ICamera SyncRenderCamera(float aspectRatio)
    {
        var global = GlobalTransform;
        _camera.Position = global.Origin;
        _camera.Forward = Vector3.Normalize(-global.Basis.Z);
        _camera.Up = Vector3.Normalize(global.Basis.Y);
        _camera.AspectRatio = aspectRatio;
        return _camera;
    }

    /// <summary>
    /// The world-space ray through <paramref name="pixel"/> (top-left origin, framebuffer pixels) of a viewport of
    /// <paramref name="viewportSize"/> seen by <paramref name="camera"/> (Godot's <c>project_ray_origin/normal</c>).
    /// </summary>
    public static (Vector3 Origin, Vector3 Direction) ProjectRay(ICamera camera, Vector2 pixel, Vector2 viewportSize)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (!(viewportSize.X > 0f && viewportSize.Y > 0f))
            return (camera.Position, camera.Forward); // no viewport area (0x0): no pixel to look through, not NaN
        var ndc = new Vector2(pixel.X / viewportSize.X * 2f - 1f, 1f - pixel.Y / viewportSize.Y * 2f);
        if (!Matrix4x4.Invert(camera.ViewMatrix * camera.ProjectionMatrix, out var inverse))
            return (camera.Position, camera.Forward);
        // z = 0.5 is inside the clip volume for both 0..1 and -1..1 depth conventions.
        var far = Vector4.Transform(new Vector4(ndc, 0.5f, 1f), inverse);
        var point = new Vector3(far.X, far.Y, far.Z) / far.W;
        return (camera.Position, Vector3.Normalize(point - camera.Position));
    }

    /// <summary>Origin of the ray through <paramref name="pixel"/> of this camera's viewport (framebuffer pixels).</summary>
    public Vector3 ProjectRayOrigin(Vector2 pixel) => RayThrough(pixel).Origin;

    /// <summary>Direction of the ray through <paramref name="pixel"/> of this camera's viewport (framebuffer pixels).</summary>
    public Vector3 ProjectRayNormal(Vector2 pixel) => RayThrough(pixel).Direction;

    /// <summary>
    /// The framebuffer pixel (top-left origin) of a viewport of <paramref name="viewportSize"/> where
    /// <paramref name="camera"/> sees <paramref name="worldPoint"/> (Godot's <c>unproject_position</c>). A point behind
    /// the camera projects mirrored through its centre, as in Godot: check <see cref="IsPositionBehind"/> first.
    /// </summary>
    public static Vector2 UnprojectPosition(ICamera camera, Vector3 worldPoint, Vector2 viewportSize)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return Project(camera.ViewMatrix * camera.ProjectionMatrix, worldPoint, viewportSize);
    }

    /// <summary>
    /// <see cref="UnprojectPosition(ICamera, Vector3, Vector2)"/> with the view-projection already multiplied, for code
    /// projecting many points per frame (markers).
    /// </summary>
    public static Vector2 Project(in Matrix4x4 viewProjection, Vector3 worldPoint, Vector2 viewportSize)
    {
        var clip = Vector4.Transform(new Vector4(worldPoint, 1f), viewProjection);
        var w = MathF.Abs(clip.W) < 1e-6f ? MathF.CopySign(1e-6f, clip.W) : clip.W; // on the camera plane: far off, not NaN
        var ndc = new Vector2(clip.X / w, clip.Y / w);
        return new Vector2((ndc.X * 0.5f + 0.5f) * viewportSize.X, (0.5f - ndc.Y * 0.5f) * viewportSize.Y);
    }

    /// <summary>
    /// The pixel of this camera's viewport (framebuffer pixels, top-left origin) where <paramref name="worldPoint"/> is
    /// seen, e.g. to place screen-space UI over a 3D point. Check <see cref="IsPositionBehind"/> first.
    /// </summary>
    public Vector2 UnprojectPosition(Vector3 worldPoint)
    {
        var size = GetViewport()?.Size ?? Vector2.One;
        return UnprojectPosition(SyncRenderCamera(AspectOf(size)), worldPoint, size);
    }

    /// <summary>True when <paramref name="worldPoint"/> is behind the camera's near plane (Godot's <c>is_position_behind</c>).</summary>
    public bool IsPositionBehind(Vector3 worldPoint)
    {
        var global = GlobalTransform;
        return Vector3.Dot(Vector3.Normalize(-global.Basis.Z), worldPoint - global.Origin) < Near;
    }

    /// <summary>
    /// The camera's view frustum in its viewport (the synced render camera, no TAA jitter), for culling bounds or points
    /// without allocating.
    /// </summary>
    public Frustum GetFrustum()
    {
        var size = GetViewport()?.Size ?? Vector2.One;
        var camera = SyncRenderCamera(AspectOf(size));
        return new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
    }

    /// <summary>True when <paramref name="worldPoint"/> is inside the view frustum (Godot's <c>is_position_in_frustum</c>).</summary>
    public bool IsPositionInFrustum(Vector3 worldPoint) => GetFrustum().Contains(worldPoint);

    /// <summary>
    /// The six frustum planes (left, right, bottom, top, near, far), normalised, into <paramref name="planes"/> (at least
    /// six long; Godot's <c>get_frustum</c> without the array). Unlike Godot's, the normals point <b>inwards</b>, as
    /// <see cref="Frustum"/>'s do: a point is inside when every <c>Plane.DotCoordinate</c> is ≥ 0.
    /// </summary>
    public void GetFrustumPlanes(Span<Plane> planes) => GetFrustum().CopyPlanes(planes);

    private (Vector3 Origin, Vector3 Direction) RayThrough(Vector2 pixel)
    {
        var size = GetViewport()?.Size ?? Vector2.One;
        return ProjectRay(SyncRenderCamera(AspectOf(size)), pixel, size);
    }

    // A viewport with no size yet (0×0) projects with a square aspect: finite results, never NaN.
    private static float AspectOf(Vector2 size) => size.X > 0f && size.Y > 0f ? size.X / size.Y : 1f;

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        GetViewport()?.AddCamera(this);
    }

    protected override void OnExitTree()
    {
        GetViewport()?.RemoveCamera(this);
        base.OnExitTree();
    }
}
