using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// What the tree's root viewport shows of the 3D world, as a world resource: a system takes it as <c>Res&lt;SceneView&gt;</c>, to pick with the mouse or to turn something to
/// the player. From the last frame, with a <see cref="Ecs.CameraView"/> or a <see cref="Camera3D"/>. Places are in the coordinates of the nodes, as in physics queries.
/// </summary>
public struct SceneView
{
    private Matrix4x4 _toWorld; // from the depth buffer's space
    private Vector2 _size; // of the window, in the coordinates of the mouse

    /// <summary>There is a camera. Without one, the rest is zero.</summary>
    public bool HasCamera { readonly get; private set; }

    /// <summary>Where the camera is.</summary>
    public Vector3 Position { readonly get; private set; }

    /// <summary>Where it looks, with a length of 1.</summary>
    public Vector3 Forward { readonly get; private set; }

    /// <summary>What is seen at a place in the window: a ray from the camera, with a direction of length 1.</summary>
    /// <param name="point">Such as <see cref="InputState.MousePosition"/> or <see cref="ActionInput.Position"/>.</param>
    public readonly (Vector3 Origin, Vector3 Direction) RayThrough(Vector2 point)
    {
        if (!(_size.X > 0f && _size.Y > 0f))
            return (Position, Forward);
        var far = Vector4.Transform(new Vector4(point.X / _size.X * 2f - 1f, 1f - point.Y / _size.Y * 2f, 0.5f, 1f), _toWorld);
        return (Position, Vector3.Normalize(new Vector3(far.X, far.Y, far.Z) / far.W - Position));
    }

    /// <summary>What <paramref name="viewport"/> shows now.</summary>
    internal static SceneView Of(SceneViewport viewport)
    {
        if (viewport.ViewCamera is not { } seenBy)
            return default;
        var camera = seenBy.SyncRenderCamera(Camera3D.AspectOf(viewport.Size));
        var view = new SceneView { HasCamera = true, Position = camera.Position, Forward = camera.Forward };
        if (Matrix4x4.Invert(camera.ViewMatrix * camera.ProjectionMatrix, out view._toWorld))
            view._size = viewport.Size / (viewport.PointScale > 0f ? viewport.PointScale : 1f);
        return view;
    }
}
