using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Has the <see cref="OffscreenView"/>s of a tree's entities drawn: a <see cref="SubViewport"/> outside of the tree for each, with this world or the view's own.</summary>
internal sealed class OffscreenViews(SceneTree tree, World world)
{
    private readonly Query _query = world.Query<RendersTo>();
    private readonly EntitySlots<Shown> _slots = new();
    private readonly List<(Shown Shown, Entity Entity)> _frame = [];
    private readonly Action<Shown> _release = static shown => shown.Release();

    /// <summary>Views that are drawn now.</summary>
    public int Count => _slots.InUse;

    /// <summary>Once a frame, when transforms are final.</summary>
    public void Process(float delta)
    {
        if (_query.IsEmpty && _slots.InUse == 0)
            return;
        _slots.Begin();
        _frame.Clear();
        foreach (var chunk in _query)
        {
            var targets = chunk.ReadColumn<RendersTo>();
            for (var i = 0; i < targets.Length; i++)
            {
                var entity = chunk.Entities[i];
                if (targets[i].View.Value is not { } view || (view.Shown != entity && !view.Shown.IsNull))
                    continue; // another entity's, until that is gone
                var slot = targets[i].Slot;
                if (!_slots.Meet(slot, entity))
                    chunk.Column<RendersTo>()[i].Slot = slot = _slots.Give(entity, static () => new Shown());
                var shown = _slots[slot];
                if (!ReferenceEquals(shown.View, view))
                    shown.Show(view, entity);
                _frame.Add((shown, entity));
            }
        }

        _slots.TakeBack(_release);
        foreach (var (shown, entity) in _frame)
            shown.Update(tree, world, entity, delta);
        _frame.Clear();
    }

    /// <summary>Lets go of all of them.</summary>
    public void Clear() => _slots.Clear(_release);

    private sealed class Shown : IDisposable
    {
        private EntityCamera? _camera;
        private CameraScroll2D _scroll = new();
        private Studio? _studio;

        public OffscreenView? View { get; private set; }

        public void Show(OffscreenView view, Entity entity)
        {
            Release();
            (View, view.Shown) = (view, entity);
            _scroll.Start();
        }

        public void Dispose() => Release();

        public void Release()
        {
            _studio?.Dispose();
            _studio = null;
            if (View is not { } view)
                return;
            (view.Viewport.CanvasEntities, view.Viewport.EntityCamera) = (null, null);
            view.Viewport.DrawFor(null);
            view.Shown = default;
            View = null;
        }

        public void Update(SceneTree tree, World world, Entity entity, float delta)
        {
            var view = View!;
            var viewport = view.Viewport;
            var color = view.ClearColor;
            viewport.ClearColor = System.Drawing.Color.FromArgb(Byte(color.A), Byte(color.R), Byte(color.G), Byte(color.B));
            viewport.SetSize(new Vector2(view.Width, view.Height));
            if (view.HasWorld)
            {
                if (_studio is null)
                {
                    (viewport.World3D, viewport.EntityCamera, viewport.HasNoCamera) = (new World3D(), null, false);
                    _studio = new Studio(tree.Servers, viewport, view.World);
                }

                if (view.UpdateMode != SubViewportUpdateMode.Disabled)
                    _studio.Process(delta);
            }
            else
            {
                LookAt(tree, world, entity, viewport, delta);
            }

            viewport.DrawFor(tree);

            static int Byte(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
        }

        // The game's world through the camera of the entity.
        private void LookAt(SceneTree tree, World world, Entity entity, SubViewport viewport, float delta)
        {
            var origin = tree.Root.World3D;
            viewport.World3D = origin;
            viewport.HasNoCamera = false;
            viewport.CanvasEntities = tree.CanvasEntities;
            viewport.Disable3D = !world.Has<CameraView>(entity) && world.Has<CameraView2D>(entity);
            if (viewport.Disable3D)
            {
                var view = world.Read<CameraView2D>(entity);
                if (!view.Enabled || view.Zoom.X == 0f || view.Zoom.Y == 0f || !world.Has<LocalTransform2D>(entity))
                {
                    viewport.HasNoCamera = true;
                    return;
                }

                var at = (world.TryGet<GlobalTransform2D>(entity, out var global) ? global : GlobalTransform2D.From(world.Read<LocalTransform2D>(entity))).Value;
                viewport.CanvasTransform = _scroll.Update(view, at.Origin, at.Rotation, viewport.GetVisibleRect().Size, delta);
                return;
            }

            if (!world.TryGet<CameraView>(entity, out var camera) || !camera.Enabled || !world.Has<LocalTransform>(entity))
            {
                viewport.HasNoCamera = true; // the picture stays
                return;
            }

            if (_camera is null || !ReferenceEquals(_camera.Viewport, viewport))
                _camera = new EntityCamera(viewport, world);
            var chunk = world.Locate(entity, out var row);
            _camera.Show(camera, EntityPlace.Model(new ChunkView(chunk, world.ChangeTick), row, origin.OriginCell));
        }
    }

    /// <summary>The world of a view's own, with what the tree does each frame to show its world.</summary>
    private sealed class Studio(ServerRegistry servers, SubViewport viewport, World world) : IDisposable
    {
        private readonly EntityLighting _lighting = new(viewport, world);
        private readonly EntityCamera2D _camera2D = new(viewport, world);
        private readonly ParticleEmitters _particles = new(servers, viewport.World3D, world);
        private readonly ParticleEmitters2D _particles2D = new(servers, world);
        private readonly Animators _animators = new(world);
        private readonly SpriteAnimators _sprites = new(world);
        private readonly CanvasEntities _canvas = new(world);
        private readonly Query _flat = world.QueryBuilder().With<CameraView2D>().Without<RendersTo>().Build();
        private readonly Query _deep = world.QueryBuilder().With<CameraView>().Without<RendersTo>().Build();

        public void Process(float delta)
        {
            world.Skeletons.Prepare();
            _animators.Advance(delta, fixedStep: false);
            _sprites.Advance(delta);
            world.SpineFigures.Advance(delta);
            world.PropagateTransforms();

            viewport.Disable3D = _deep.IsEmpty && !_flat.IsEmpty;
            _canvas.Canvas.Particles = _particles2D;
            viewport.CanvasEntities = _canvas;
            _camera2D.Update(delta);
            _lighting.Gather();
            world.SpineFigures.Gather(viewport.World3D, servers.Render);
            world.ReferenceGrids.Gather(viewport.World3D, servers.Render);
            _particles.Process(delta);
            _particles2D.Process(delta);
        }

        public void Dispose()
        {
            _lighting.Clear();
            viewport.World3D.ReflectionAtlas?.Dispose();
            _particles.Dispose();
            _particles2D.Dispose();
            world.SpineFigures.Clear();
            world.ReferenceGrids.Clear();
        }
    }
}
