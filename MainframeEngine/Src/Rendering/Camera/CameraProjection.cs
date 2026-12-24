using System.Numerics;

namespace MainframeEngine;

/// <summary>From the pixels of a view to the world, and back.</summary>
public static class CameraProjection
{
    /// <summary>
    /// The world-space ray through <paramref name="pixel"/> (top-left origin, framebuffer pixels) of a view of
    /// <paramref name="viewportSize"/> seen by <paramref name="camera"/>. The camera of an entity has
    /// <see cref="Ecs.CameraView.RayThrough"/>.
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

    /// <summary>
    /// The framebuffer pixel (top-left origin) of a view of <paramref name="viewportSize"/> where <paramref name="camera"/> sees
    /// <paramref name="worldPoint"/>. A point behind the camera projects mirrored through its centre.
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

    /// <summary>Puts <paramref name="camera"/> where <paramref name="global"/> is, looking along its <c>-Z</c>.</summary>
    internal static void Place(PerspectiveCamera camera, in Transform3D global, float aspectRatio)
    {
        camera.Position = global.Origin;
        camera.Forward = Vector3.Normalize(-global.Basis.Z);
        camera.Up = Vector3.Normalize(global.Basis.Y);
        camera.AspectRatio = aspectRatio;
    }

    /// <summary>The aspect ratio of a view. One with no size yet (0×0) has a square one: finite results, never NaN.</summary>
    internal static float AspectOf(Vector2 size) => size.X > 0f && size.Y > 0f ? size.X / size.Y : 1f;
}
