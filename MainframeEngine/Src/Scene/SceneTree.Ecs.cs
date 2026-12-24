using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The world resource with the time the running <see cref="Schedule"/> advances by, set by the <see cref="SceneTree"/> before it
/// runs one: a system takes it as <c>Res&lt;ScheduleTime&gt;</c>.
/// </summary>
public struct ScheduleTime
{
    /// <summary>Seconds of game time: the fixed step in <see cref="Schedule.FixedUpdate"/>, the frame's in the others.</summary>
    public float Delta;
}

/// <content>The tree's ECS world and schedules (docs/engine/ecs.md#in-a-scene-tree).</content>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Shutdown disposes the world; one that is collected instead frees its memory itself.")]
public sealed partial class SceneTree
{
    private static readonly SettingsMenuOptions s_settingsMenu = new() { PauseTree = true };
    private World? _world;
    private Schedules? _schedules;
    private NodeEntities<LocalTransform>? _entities3D;
    private NodeEntities<LocalTransform2D>? _entities2D;
    private int _originChanges;
    private ParticleEmitters? _particles;
    private ParticleEmitters2D? _particles2D;
    private EntityLighting? _lighting;
    private InputRebinding? _rebinding;
    private Animators? _animators;
    private SpriteAnimators? _spriteAnimators;
    private EntityCamera2D? _camera2D;
    private DayCycles? _days;
    private OffscreenViews? _views;
    private CanvasEntities? _canvas;

    /// <summary>
    /// The ECS world beside the tree. The first use creates it; from then on every <see cref="Node3D"/> and <see cref="Node2D"/>
    /// in the tree has an <see cref="Node3D.Entity"/> in it whose transform is the node's (docs/engine/transforms.md#nodes). A game that never asks for
    /// it pays nothing.
    /// </summary>
    public World World => _world ?? CreateWorld();

    /// <summary>
    /// The systems of <see cref="World"/>, run by <see cref="Tick"/>: <see cref="Schedule.FixedUpdate"/> in every physics step
    /// after the nodes and before the physics servers, <see cref="Schedule.Update"/> after the nodes' process callbacks,
    /// <see cref="Schedule.PostUpdate"/> and <see cref="Schedule.Extract"/> around the transform notifications. The first two stand
    /// still while the tree is paused or in <see cref="EditMode"/>.
    /// </summary>
    public Schedules Schedules => _schedules ??= new Schedules(World);

    /// <summary>The node an entity of <see cref="World"/> stands for, or null for an entity of its own.</summary>
    public Node? NodeOf(Entity entity) => _entities3D?.NodeOf(entity) ?? _entities2D?.NodeOf(entity);

    /// <summary>
    /// Copies the live particles of an entity's <see cref="ParticleEmitter3D"/> into <paramref name="destination"/> (up to its length), as
    /// <see cref="GpuParticles3D.GetParticles"/> does for a node's. Returns how many; 0 for an entity without particles.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="destination">Where they go.</param>
    /// <exception cref="InvalidOperationException">Its effect simulates on the GPU.</exception>
    public int GetParticles(Entity entity, Span<ParticleState> destination) =>
        _world is null || !_world.IsAlive(entity) ? 0
        : _world.Has<ParticleEmitter2D>(entity) ? _particles2D?.GetParticles(entity, destination) ?? 0
        : _particles?.GetParticles(entity, destination) ?? 0;

    /// <summary>
    /// Starts one particle of an entity's <see cref="ParticleEmitter3D"/> now, as <see cref="GpuParticles3D.EmitParticle"/> does for a node's: random like the others, and then with
    /// what <paramref name="flags"/> say. It lives one lifetime of the effect in a free slot, also while the emitter does not emit. Without a free slot the oldest particle makes room on
    /// the CPU, and nothing is started on the GPU.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="transform">Where it starts, and with its X axis how large it is. In the world, or in the emitter's space with <see cref="ParticleEffect3D.LocalCoords"/>.</param>
    /// <param name="velocity">In metres per second.</param>
    /// <param name="color">Instead of the material's.</param>
    /// <param name="flags">What of these to use.</param>
    public void EmitParticle(Entity entity, in Transform3D transform, Vector3 velocity, Color color, GpuParticles3D.EmitFlags flags)
    {
        if (_world is not null)
            Particles(_world).EmitParticle(entity, transform, velocity, color, flags);
    }

    private ParticleEmitters Particles(World world) => _particles ??= new ParticleEmitters(Servers, Root.World3D, world);

    internal void OnNodeMoved(Node3D node) => _entities3D!.OnMoved(node);

    internal void OnNodeMoved(Node2D node) => _entities2D!.OnMoved(node);

    /// <summary><see cref="World"/> if it was asked for: reading this does not create it.</summary>
    internal World? WorldOrNull => _world;

    private World CreateWorld()
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        _world = new World();
        _entities3D = new NodeEntities<LocalTransform>(_world);
        _entities2D = new NodeEntities<LocalTransform2D>(_world);
        _originChanges = World3D.OriginChanges;
        _world.SetResource(Input);
        _rebinding = new InputRebinding(Input);
        _world.SetResource(_rebinding);
        _world.SetResource(Servers);
        _world.SetResource(Servers.Get<Networking.MultiplayerApi>()!); // null without one, which systems can see
        _world.SetResource(default(GameExit));
        _world.SetResource(default(NextScene));
        _world.SetResource(default(SettingsScreen));
        _world.SetResource(SceneEntities.None);
        _world.SetResource(_world.Skeletons);
        _world.SetResource(_world.Walkers);
        _world.SetResource(_world.Terrains);
        (_world.Rivers.Tree, _world.Oceans.Tree) = (this, this);
        _world.SetResource(_world.Rivers);
        _world.LightProbeBakes.Tree = this;
        _world.SetResource(_world.LightProbeBakes);
        _world.SetResource(Root.World3D.Water);
        _world.SetResource(_world.UiPages);
        _world.SetResource(_world.LabelTexts);
        _world.SetResource(_world.SpineFigures);
        _world.SetResource(_world.MusicPlayers);
        _world.SetResource(Root.World3D.DirectSpaceState);
        _world.SetResource(Root.World2D.DirectSpaceState);
        _world.SetResource(default(SceneView));
        _world.SetResource(new CanvasView { ToWindow = Transform2D.Identity }); // until the first frame
        _world.SetResource(default(GamePause));
        _world.SetResource(Root.DebugLines);
        _world.SetResource<SceneEnvironment>(null!); // none, which systems can see, instead of an error
        LinkSubtree(Root);
        return _world;

        void LinkSubtree(Node node)
        {
            AddEntity(node);
            var children = node.Children;
            for (var i = 0; i < children.Count; i++)
            {
                if (_nodesById.ContainsKey(children[i].Id)) // not one that is still to enter, or has just left
                    LinkSubtree(children[i]);
            }
        }
    }

    private void AddEntity(Node node)
    {
        if (node is Node3D node3D)
            _entities3D?.Add(node3D);
        else if (node is Node2D node2D)
            _entities2D?.Add(node2D);
    }

    private void RemoveEntity(Node node)
    {
        if (node is Node3D node3D)
            _entities3D?.Remove(node3D);
        else if (node is Node2D node2D)
            _entities2D?.Remove(node2D);
    }

    private void SyncEntities()
    {
        _entities3D!.Sync();
        _entities2D!.Sync();
        if (_originChanges == World3D.OriginChanges)
            return;
        _originChanges = World3D.OriginChanges;
        foreach (var linked in _entities3D.Nodes)
        {
            if (linked is Node3D node && _world!.IsAlive(linked.LinkedEntity))
                _world.Set(linked.LinkedEntity, node.GetWorld3D()?.OriginCell ?? default);
        }
    }

    private void RunSchedule(Schedule schedule, float delta)
    {
        if (_schedules is null || _schedules.Count(schedule) == 0)
            return;
        SyncEntities();
        _world!.Skeletons.Prepare();
        _world.SetResource(new ScheduleTime { Delta = delta });
        var paused = Paused;
        _world.Resource<GamePause>().Paused = paused;
        _world.Resource<SettingsScreen>().Open = Overlay<SettingsMenu>() is not null;
        Input.BeginSystems();
        try
        {
            _schedules.Run(schedule);
        }
        finally
        {
            Input.EndSystems();
        }

        SyncEntities();
        var settings = _world.Resource<SettingsScreen>();
        if (!settings.Open)
            Overlay<SettingsMenu>()?.Close(); // the game goes on if it did before, unless a system says otherwise
        if (_world.Resource<GamePause>().Paused != paused)
            Paused = !paused;
        if (settings.Open && !EditMode)
            SettingsMenu.Open(this, settings.Options ?? s_settingsMenu);
        ref var next = ref _world.Resource<NextScene>();
        if (next.Path is { } path)
        {
            var withLoadingScreen = next.WithLoadingScreen;
            next = default;
            if (withLoadingScreen)
                LoadBehindScreen(path);
            else
                ChangeSceneToFile(path);
        }

        ref var exit = ref _world.Resource<GameExit>();
        if (exit.Code is not { } code)
            return;
        exit.Code = null;
        Quit(code);
    }

    private void LoadBehindScreen(string path)
    {
        var load = ChangeSceneToFileAsync(path);
        var (source, title) = LoadingScreenLook;
        if (source is not "" && Servers.Get<UiServer>() is not null) // empty: the project has none
            LoadingScreen.Show(this, load, source, title);
    }

    /// <summary>The systems that finish the frame's transforms, then the transforms themselves.</summary>
    private void PostUpdateWorld(float delta)
    {
        if (_world is null)
            return;
        SyncScenery(_world); // what systems spawned and edited
        Animate(delta, fixedStep: false);
        MoveSun(delta);
        if (!Paused && !EditMode)
            _world.Walkers.Process(this, delta);
        RunSchedule(Schedule.PostUpdate, delta);
        if (_schedules is not null && _schedules.Count(Schedule.PostUpdate) > 0)
            return; // ends by working them out
        SyncEntities();
        _world.PropagateTransforms();
    }

    // Ground, water and trees of the entities: what shows them is spawned here, and stands where it belongs.
    private void SyncScenery(World world)
    {
        world.Terrains.Sync(Root.World3D);
        if (world.Rivers.Sync(Root.World3D) | world.Oceans.Sync(Root.World3D) | world.Sprays.Sync()
            | world.TreeInstances.Sync() | world.Forests.Sync())
            world.PropagateTransforms();
    }

    // The clips of the entities, while nothing stands still.
    private void Animate(float delta, bool fixedStep)
    {
        if (_world is null || Paused || EditMode)
            return;
        _animators ??= new Animators(_world);
        _animators.Advance(delta, fixedStep);
        if (fixedStep)
            return;
        _spriteAnimators ??= new SpriteAnimators(_world);
        _spriteAnimators.Advance(delta);
        _world.SpineFigures.Advance(delta);
    }

    /// <summary>The particles of the entities, for tests; null before the first frame with a world.</summary>
    internal ParticleEmitters? ParticleEmitters => _particles;

    /// <summary>Those on the 2D canvas.</summary>
    internal ParticleEmitters2D? ParticleEmitters2D => _particles2D;

    /// <summary>What the entities have on the 2D canvas; null without a world.</summary>
    internal CanvasEntities? CanvasEntities
    {
        get
        {
            if (_world is null)
                return null;
            _canvas ??= new CanvasEntities(_world);
            _canvas.Canvas.Particles = _particles2D;
            return _canvas;
        }
    }

    internal void ForgetCanvas() => _canvas = null;

    // The entities' lights, decals, probes and camera, once the frame's transforms are done.
    private void GatherLighting(float delta)
    {
        if (_world is null)
            return;
        _lighting ??= new EntityLighting(Root, _world);
        _lighting.Gather(); // finds the camera too
        _world.SetResource(SceneView.Of(Root));
        var view = Root.ViewCamera;
        _world.Terrains.Show(Root.CameraOverride?.Position ?? view?.Eye, delta);
        _world.Oceans.Show(view?.Eye, view?.Fov ?? 0f, Root.Size.Y);
        _world.SpineFigures.Gather(Root.World3D, Servers.Render);
        _world.ReferenceGrids.Gather(Root.World3D, Servers.Render);
    }

    // The 2D camera of the entities, once the frame's transforms are done.
    private void MoveCanvas(float delta)
    {
        if (_world is null || EditMode)
            return;
        _camera2D ??= new EntityCamera2D(Root, _world);
        _camera2D.Update(Paused ? 0f : delta);
    }

    // The sun and the moon of the entities. A game that starts paused has them too.
    private void MoveSun(float delta)
    {
        if (EditMode)
            return;
        _days ??= new DayCycles(_world!);
        _days.Advance(Root.World3D.Environment?.Settings ?? (_world!.HasResource<SceneEnvironment>() ? _world.Resource<SceneEnvironment>() : null), Paused ? 0f : delta);
    }

    // The clouds of an environment that is a resource, which has no node to move them.
    private void DriftClouds(float delta)
    {
        if (_world is not null && _world.HasResource<SceneEnvironment>())
            _world.Resource<SceneEnvironment>()?.Advance(delta);
    }

    // The entities' particles, once the frame's transforms are done: on the CPU now, on the GPU queued for the frame. While the tree is paused they
    // stand still but are still drawn.
    private void ProcessParticles(float delta)
    {
        if (_world is null || EditMode)
            return;
        Particles(_world).Process(Paused ? 0f : delta);
        _particles2D ??= new ParticleEmitters2D(Servers, _world);
        _particles2D.Process(Paused ? 0f : delta);
    }

    // The pictures that entities draw of this world and of others, once all else in this one is where it belongs.
    private void ProcessViews(float delta)
    {
        if (_world is null || EditMode)
            return;
        _views ??= new OffscreenViews(this, _world);
        _views.Process(Paused ? 0f : delta);
    }

    private void DisposeWorld()
    {
        _views?.Clear();
        _views = null;
        _canvas = null;
        _lighting?.Clear();
        _lighting = null;
        _particles?.Dispose();
        _particles = null;
        _particles2D?.Dispose();
        _particles2D = null;
        _animators = null;
        _spriteAnimators = null;
        _camera2D = null;
        _days = null;
        _world?.Terrains.Clear();
        _world?.Rivers.Clear();
        _world?.Oceans.Clear();
        _world?.Sprays.Clear();
        _world?.TreeInstances.Clear();
        _world?.Forests.Clear();
        _world?.LightProbeBakes.Clear();
        _world?.UiPages.Close();
        _world?.MusicPlayers.Clear();
        _world?.SpineFigures.Clear();
        _world?.ReferenceGrids.Clear();
        ReleaseEntityScene();
        _world?.Dispose();
        _world = null;
        _rebinding = null;
        _schedules = null;
        _entities3D = null;
        _entities2D = null;
    }
}
