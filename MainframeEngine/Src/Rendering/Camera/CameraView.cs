using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// A perspective camera where an entity is, looking along its <c>-Z</c>: what <see cref="Camera3D"/> is for a node
/// (docs/rendering/camera-and-environment-of-entities.md). With a <see cref="LocalTransform"/> it is what the tree's root viewport is seen
/// through, unless that has a <see cref="Camera3D"/>. Of several, the one with the highest <see cref="Priority"/> is used.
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

    /// <inheritdoc cref="Camera3D.ShadowQualityLimit"/>
    public ShadowQuality ShadowQualityLimit = ShadowQuality.High;

    /// <summary>The lens, as <see cref="Camera3D.Attributes"/>: depth of field and film effects in place of the environment's.</summary>
    public ResourceHandle<CameraAttributesPractical> Attributes;

    /// <summary>The settings of a node.</summary>
    /// <param name="node">The node.</param>
    public static CameraView From(Camera3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new CameraView
        {
            Fov = node.Fov,
            Near = node.Near,
            Far = node.Far,
            ShadowQualityLimit = node.ShadowQualityLimit,
            Attributes = node.Attributes is { } attributes ? ResourceHandle.Of(attributes) : default,
        };
    }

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
