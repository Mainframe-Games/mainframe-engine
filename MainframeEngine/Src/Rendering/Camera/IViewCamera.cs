using System.Numerics;

namespace MainframeEngine;

/// <summary>What a viewport is seen through: its <see cref="Camera3D"/>, or the <see cref="Ecs.CameraView"/> of an entity.</summary>
internal interface IViewCamera
{
    SceneViewport? Viewport { get; }

    Transform3D GlobalTransform { get; }

    float Fov { get; }

    float Near { get; }

    CameraAttributesPractical? Attributes { get; }

    ShadowQuality ShadowQualityLimit { get; }

    /// <summary>The camera math at the global transform, for a view of <paramref name="aspectRatio"/>.</summary>
    ICamera SyncRenderCamera(float aspectRatio);
}

/// <summary>What the engine asks of either kind of camera.</summary>
internal static class ViewCameraExtensions
{
    extension(IViewCamera camera)
    {
        public Vector3 Eye => camera.GlobalTransform.Origin;

        /// <summary>The frustum in the camera's viewport, without the TAA jitter.</summary>
        public Frustum ViewFrustum()
        {
            var render = camera.SyncRenderCamera(Camera3D.AspectOf(camera.Viewport?.Size ?? Vector2.One));
            return new Frustum(render.ViewMatrix * render.ProjectionMatrix);
        }

        /// <summary>The ray through <paramref name="pixel"/> of the camera's viewport (framebuffer pixels).</summary>
        public (Vector3 Origin, Vector3 Direction) RayThrough(Vector2 pixel)
        {
            var size = camera.Viewport?.Size ?? Vector2.One;
            return Camera3D.ProjectRay(camera.SyncRenderCamera(Camera3D.AspectOf(size)), pixel, size);
        }
    }
}
