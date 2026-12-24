using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="CameraView2D"/> that moves the canvas of a viewport, once a frame when transforms are final.</summary>
internal sealed class EntityCamera2D(SceneViewport viewport, World world)
{
    private readonly Query _query = world.QueryBuilder().With<CameraView2D>().With<LocalTransform2D>().Without<RendersTo>().Build();
    private readonly OrthographicCamera _camera = CameraScroll2D.NewRenderCamera();
    private CameraScroll2D _scroll = new();
    private CameraView2D _view;
    private Vector2 _at;
    private float _rotation;
    private Entity _entity;

    /// <summary>Finds the camera in use and moves the view on by <paramref name="delta"/> seconds.</summary>
    public void Update(float delta)
    {
        var before = _entity;
        Find();
        var root = viewport;
        if (!_entity.IsNull && root.ActiveCamera2D is null)
        {
            if (_entity != before)
                _scroll.Start(); // a cut
            root.CanvasTransform = _scroll.Update(_view, _at, _rotation, root.GetVisibleRect().Size, delta);
        }
        else if (!before.IsNull)
        {
            _entity = default;
            if (root.ActiveCamera2D is null)
                root.CanvasTransform = Transform2D.Identity;
        }

        root.EntityCamera2D = _entity.IsNull ? null : this;
        Show(root);
    }

    /// <summary>The camera that the 3D world is drawn through when there is none for 3D, as <see cref="Camera2D.SyncRenderCamera"/>.</summary>
    public ICamera SyncRenderCamera()
    {
        _scroll.Aim(_camera, viewport.GetVisibleRect().Size, 1f / _view.Zoom.X, CameraScroll2D.DefaultDistance);
        return _camera;
    }

    private void Show(SceneViewport root)
    {
        var points = root.PointScale > 0f ? 1f / root.PointScale : 1f;
        var size = root.GetVisibleRect().Size;
        world.SetResource(new CanvasView
        {
            ToWindow = Transform2D.FromTrs(Vector2.Zero, 0f, new Vector2(points)) * root.StretchTransform * root.CanvasTransform,
            ScreenSize = size,
            Seen = new Rect2(Vector2.Zero, size).Transformed(root.CanvasTransform.AffineInverse()),
        });
    }

    private void Find()
    {
        var found = default(Entity);
        foreach (var chunk in _query)
        {
            var views = chunk.ReadColumn<CameraView2D>();
            for (var i = 0; i < views.Length; i++)
            {
                ref readonly var view = ref views[i];
                var entity = chunk.Entities[i];
                if (!view.Enabled || view.Zoom.X == 0f || view.Zoom.Y == 0f
                    || (!found.IsNull && (view.Priority < _view.Priority || (view.Priority == _view.Priority && entity != _entity))))
                    continue;
                found = entity;
                _view = view;
                var place = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>()[i] : GlobalTransform2D.From(chunk.ReadColumn<LocalTransform2D>()[i]);
                (_at, _rotation) = (place.Value.Origin, place.Value.Rotation);
            }
        }

        _entity = found;
    }
}
