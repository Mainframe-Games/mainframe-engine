using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// A perspective camera where an entity is, looking along its <c>-Z</c>
/// (docs/rendering/camera-and-environment-of-entities.md). With a <see cref="LocalTransform"/> it is what the window shows the world
/// through. Of several, the one with the highest <see cref="Priority"/> is used.
/// </summary>
[Component]
public struct CameraView()
{
    /// <summary>Vertical field of view in degrees.</summary>
    public float Fov = 45f;

    /// <summary>The distance the view starts at, in metres.</summary>
    public float Near = 0.1f;

    /// <summary>The distance the view ends at, in metres.</summary>
    public float Far = 1000f;

    /// <summary>False: the camera is not looked through.</summary>
    public bool Enabled = true;

    /// <summary>The camera with the highest is used; among equals the one that was in use, else any.</summary>
    public int Priority;

    /// <summary>
    /// The highest shadow quality its view renders with (issue #303): lower than the project's
    /// (<see cref="RenderServer.ShadowQuality"/>) for a far or overview camera. Changing the level the shadow pass uses re-creates the
    /// maps whose size changes, once. <see cref="ShadowQuality.Off"/> counts as <see cref="ShadowQuality.Low"/>.
    /// </summary>
    public ShadowQuality ShadowQualityLimit = ShadowQuality.High;

    /// <summary>The lens (ADR 0168): depth of field and film effects in place of the environment's.</summary>
    public ResourceHandle<CameraAttributesPractical> Attributes;

    /// <summary>
    /// The ray through a pixel of a view, for picking with the mouse: from the camera, with a direction of length 1.
    /// </summary>
    /// <param name="place">The camera's global transform.</param>
    /// <param name="pixel">The pixel, from the top left.</param>
    /// <param name="viewSize">The size of the view in the same pixels.</param>
    public readonly (Vector3 Origin, Vector3 Direction) RayThrough(in GlobalTransform place, Vector2 pixel, Vector2 viewSize)
    {
        var at = place.ToTransform3D();
        var right = Vector3.Normalize(at.Basis.X);
        var up = Vector3.Normalize(at.Basis.Y);
        var forward = Vector3.Normalize(-at.Basis.Z);
        if (!(viewSize.X > 0f && viewSize.Y > 0f))
            return (at.Origin, forward);
        var reach = MathF.Tan(float.DegreesToRadians(Fov) * 0.5f);
        var x = (pixel.X / viewSize.X * 2f - 1f) * reach * (viewSize.X / viewSize.Y);
        var y = (1f - pixel.Y / viewSize.Y * 2f) * reach;
        return (at.Origin, Vector3.Normalize(forward + right * x + up * y));
    }
}
