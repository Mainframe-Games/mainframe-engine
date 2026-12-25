using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="CameraView"/> that a viewport is seen through, copied once a frame when transforms are final.</summary>
internal sealed class EntityCamera
{
    private readonly Query _query;
    private PerspectiveCamera _camera = new(); // one for each entity: the renderer takes another one for a cut
    private Entity _entity;
    private float _placedFor = float.NaN; // the aspect ratio that _camera is placed with; NaN before

    public EntityCamera(SceneViewport viewport, World world)
    {
        Viewport = viewport;
        _query = world.QueryBuilder().With<CameraView>().With<LocalTransform>().Without<RendersTo>().Build();
    }

    public SceneViewport Viewport { get; }

    public Transform3D GlobalTransform { get; private set; } = Transform3D.Identity;

    public Vector3 Eye => GlobalTransform.Origin;

    public float Fov => _camera.FieldOfView;

    public float Near => _camera.Near;

    public CameraAttributesPractical? Attributes { get; private set; }

    public ShadowQuality ShadowQualityLimit { get; private set; } = ShadowQuality.High;

    /// <summary>Finds the camera in use and shows it to the viewport, or null when there is none.</summary>
    public void Gather()
    {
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
                place = EntityPlace.Model(chunk, i, Viewport.World3D.OriginCell);
            }
        }

        if (!found)
        {
            Clear();
            return;
        }

        if (_entity != bestEntity && !_entity.IsNull)
            _camera = new PerspectiveCamera();
        _entity = bestEntity;
        Show(best, place);
    }

    /// <summary>Shows the viewport through a camera that was found otherwise.</summary>
    public void Show(in CameraView best, in Matrix4x4 place)
    {
        GlobalTransform = Transform3D.FromMatrix4x4(place);
        _camera.FieldOfView = best.Fov;
        _camera.Near = best.Near;
        _camera.Far = best.Far;
        Attributes = best.Attributes.Value;
        ShadowQualityLimit = best.ShadowQualityLimit < ShadowQuality.Low ? ShadowQuality.Low : best.ShadowQualityLimit;
        _placedFor = float.NaN;
        Viewport.ViewCamera = this;
    }

    public void Clear()
    {
        _entity = default;
        Attributes = null;
        Viewport.ViewCamera = null;
    }

    /// <summary>The camera math at the global transform, for a view of <paramref name="aspectRatio"/>.</summary>
    public ICamera SyncRenderCamera(float aspectRatio)
    {
        if (_placedFor != aspectRatio)
        {
            RenderLane.Join();
            CameraProjection.Place(_camera, GlobalTransform, aspectRatio);
            _placedFor = aspectRatio;
        }

        return _camera;
    }

    /// <summary>The frustum in the viewport, without the TAA jitter.</summary>
    public Frustum ViewFrustum()
    {
        var render = SyncRenderCamera(CameraProjection.AspectOf(Viewport.Size));
        return new Frustum(render.ViewMatrix * render.ProjectionMatrix);
    }

    /// <summary>The ray through <paramref name="pixel"/> of the viewport (framebuffer pixels).</summary>
    public (Vector3 Origin, Vector3 Direction) RayThrough(Vector2 pixel) =>
        CameraProjection.ProjectRay(SyncRenderCamera(CameraProjection.AspectOf(Viewport.Size)), pixel, Viewport.Size);
}
