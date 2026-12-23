using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="CameraView"/> the tree's root viewport is seen through, copied once a frame when transforms are final.</summary>
internal sealed class EntityCamera : IViewCamera
{
    private readonly SceneTree _tree;
    private readonly Query _query;
    private readonly PerspectiveCamera _camera = new();
    private Entity _entity;

    public EntityCamera(SceneTree tree, World world)
    {
        _tree = tree;
        _query = world.Query<CameraView, LocalTransform>();
    }

    public SceneViewport Viewport => _tree.Root;

    SceneViewport? IViewCamera.Viewport => _tree.Root;

    public Transform3D GlobalTransform { get; private set; } = Transform3D.Identity;

    public float Fov => _camera.FieldOfView;

    public float Near => _camera.Near;

    public CameraAttributesPractical? Attributes { get; private set; }

    public ShadowQuality ShadowQualityLimit { get; private set; } = ShadowQuality.High;

    /// <summary>Finds the camera in use and shows it to the root viewport, or null when there is none.</summary>
    public void Gather()
    {
        var root = _tree.Root;
        var found = false;
        var best = default(CameraView);
        var bestEntity = default(Entity);
        var place = Matrix4x4.Identity;
        foreach (var chunk in _query)
        {
            var views = chunk.ReadColumn<CameraView>();
            var entities = chunk.Entities;
            for (var i = 0; i < views.Length; i++)
            {
                ref readonly var view = ref views[i];
                if (!view.Enabled || (found && (view.Priority < best.Priority || (view.Priority == best.Priority && entities[i] != _entity))))
                    continue;
                found = true;
                best = view;
                bestEntity = entities[i];
                place = EntityPlace.Model(chunk, i, root.World3D.OriginCell);
            }
        }

        if (!found)
        {
            Clear();
            return;
        }

        _entity = bestEntity;
        GlobalTransform = Transform3D.FromMatrix4x4(place);
        _camera.FieldOfView = best.Fov;
        _camera.Near = best.Near;
        _camera.Far = best.Far;
        Attributes = best.Attributes.Value;
        ShadowQualityLimit = best.ShadowQualityLimit < ShadowQuality.Low ? ShadowQuality.Low : best.ShadowQualityLimit;
        root.EntityCamera = this;
    }

    public void Clear()
    {
        _entity = default;
        Attributes = null;
        _tree.Root.EntityCamera = null;
    }

    public ICamera SyncRenderCamera(float aspectRatio)
    {
        Camera3D.Place(_camera, GlobalTransform, aspectRatio);
        return _camera;
    }
}
