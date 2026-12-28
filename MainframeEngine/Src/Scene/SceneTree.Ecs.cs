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
    public double Delta;

    /// <summary>
    /// Seconds of game time since the tree began, with this step: the sum of the deltas that <see cref="Schedule.Update"/> had, or the fixed steps' in
    /// <see cref="Schedule.FixedUpdate"/>. Stands still while the game does. As a double it is exact to a microsecond after a hundred years.
    /// </summary>
    public double Elapsed;

    /// <summary>Which step of its schedule this is: frames in <see cref="Schedule.Update"/>, fixed steps in <see cref="Schedule.FixedUpdate"/>, from 1 on.</summary>
    public ulong Tick;
}

/// <content>The tree's ECS world and schedules (docs/engine/ecs.md#in-a-scene-tree).</content>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Shutdown disposes the world; one that is collected instead frees its memory itself.")]
public sealed partial class SceneTree
{
    private static readonly SettingsMenuOptions s_settingsMenu = new() { PauseTree = true };
    private World? _world;
    private Schedules? _schedules;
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
    /// The world of the game's entities. The first use creates it.
    /// </summary>
    public World World => _world ?? CreateWorld();

    /// <summary>
    /// The systems of <see cref="World"/>, run by <see cref="Tick"/>: <see cref="Schedule.FixedUpdate"/> in every physics step
    /// before the physics servers, <see cref="Schedule.Update"/> after the timers,
    /// <see cref="Schedule.PostUpdate"/> and <see cref="Schedule.Extract"/> around the frame's transforms. The first two stand
    /// still while the tree is paused.
    /// </summary>
    public Schedules Schedules => _schedules ??= new Schedules(World);

    /// <summary>
    /// Copies the live particles of an entity's <see cref="ParticleEmitter3D"/> into <paramref name="destination"/> (up to its length). Returns how many; 0 for an entity without particles.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="destination">Where they go.</param>
    /// <exception cref="InvalidOperationException">Its effect simulates on the GPU.</exception>
    public int GetParticles(Entity entity, Span<ParticleState> destination) =>
        _world is null || !_world.IsAlive(entity) ? 0
        : _world.Has<ParticleEmitter2D>(entity) ? _particles2D?.GetParticles(entity, destination) ?? 0
        : _particles?.GetParticles(entity, destination) ?? 0;

    /// <summary>
    /// Starts one particle of an entity's <see cref="ParticleEmitter3D"/> now: random like the others, and then with
    /// what <paramref name="flags"/> say. It lives one lifetime of the effect in a free slot, also while the emitter does not emit. Without a free slot the oldest particle makes room on
    /// the CPU, and nothing is started on the GPU.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="transform">Where it starts, and with its X axis how large it is. In the world, or in the emitter's space with <see cref="ParticleEffect3D.LocalCoords"/>.</param>
    /// <param name="velocity">In metres per second.</param>
    /// <param name="color">Instead of the material's.</param>
    /// <param name="flags">What of these to use.</param>
    public void EmitParticle(Entity entity, in Transform3D transform, Vector3 velocity, Color color, ParticleEmitFlags flags)
    {
        if (_world is not null)
            Particles(_world).EmitParticle(entity, transform, velocity, color, flags);
    }

    private ParticleEmitters Particles(World world) => _particles ??= new ParticleEmitters(Servers, Root.World3D, world);

    /// <summary><see cref="World"/> if it was asked for: reading this does not create it.</summary>
    internal World? WorldOrNull => _world;

    /// <summary>Whether the cells of streamed worlds load on this thread (<see cref="WorldStreaming.LoadsHere"/>); before the world is created.</summary>
    internal bool LoadsCellsHere { get; init; }

    private World CreateWorld()
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        _world = new World();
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
        _world.SetResource(_world.Nearby);
        _world.SetResource(_world.Nearby2D);
        _world.Streaming.LoadsHere = LoadsCellsHere;
        _world.SetResource(_world.Streaming);
        _world.SetResource(_world.Terrains);
        (_world.Rivers.Tree, _world.Oceans.Tree, _world.Surfs.Tree) = (this, this, this);
        _world.SetResource(_world.Rivers);
        _world.SetResource(_world.Surfs);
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
        return _world;
    }

    private void RunSchedule(Schedule schedule, double delta)
    {
        if (_schedules is null || _schedules.Count(schedule) == 0)
            return;
        _world!.Skeletons.Prepare();
        _world.SetResource(schedule == Schedule.FixedUpdate
            ? new ScheduleTime { Delta = delta, Elapsed = FixedSeconds, Tick = FixedSteps }
            : new ScheduleTime { Delta = delta, Elapsed = GameSeconds, Tick = GameFrames });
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

        var settings = _world.Resource<SettingsScreen>();
        if (!settings.Open)
            Overlay<SettingsMenu>()?.Close(); // the game goes on if it did before, unless a system says otherwise
        if (_world.Resource<GamePause>().Paused != paused)
            Paused = !paused;
        if (settings.Open)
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
    private void PostUpdateWorld(double delta)
    {
        if (_world is null)
            return;
        SyncScenery(_world); // what systems spawned and edited
        Animate(delta, fixedStep: false);
        MoveSun(delta);
        if (!Paused)
            _world.Walkers.Process(this, (float)delta);
        RunSchedule(Schedule.PostUpdate, delta);
        if (_schedules is not null && _schedules.Count(Schedule.PostUpdate) > 0)
            return; // ends by working them out
        _world.PropagateTransforms();
    }

    // What systems can look for around them, where it is as the step begins.
    private void SortNearby()
    {
        if (_world is null)
            return;
        _world.Nearby.Rebuild(_world, Root.World3D.OriginCell, null);
        _world.Nearby2D.Rebuild(_world, null);
    }

    // Ground, water and trees of the entities: what shows them is spawned here, and stands where it belongs.
    private void SyncScenery(World world)
    {
        world.Terrains.Sync(Root.World3D);
        if (world.Rivers.Sync(Root.World3D) | world.Oceans.Sync(Root.World3D) | world.Surfs.Sync(Root.World3D) | world.Sprays.Sync()
            | world.TreeInstances.Sync() | world.Forests.Sync())
            world.PropagateTransforms();
    }

    // The clips of the entities, while nothing stands still.
    private void Animate(double delta, bool fixedStep)
    {
        if (_world is null || Paused)
            return;
        _animators ??= new Animators(_world);
        _animators.Advance(delta, fixedStep);
        if (fixedStep)
            return;
        _spriteAnimators ??= new SpriteAnimators(_world);
        _spriteAnimators.Advance(delta);
        _world.SpineFigures.Advance((float)delta);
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
    private void GatherLighting(double delta)
    {
        if (_world is null)
            return;
        _lighting ??= new EntityLighting(Root, _world);
        _lighting.Gather(); // finds the camera too
        _world.SetResource(SceneView.Of(Root));
        var view = Root.ViewCamera;
        _world.Terrains.Show(Root.CameraOverride?.Position ?? view?.Eye, (float)delta);
        _world.Oceans.Show(Root.CameraOverride?.Position ?? view?.Eye, (Root.CameraOverride as PerspectiveCamera)?.FieldOfView ?? view?.Fov ?? 0f, Root.Size.Y);
        _world.Surfs.Advance(Root.CameraOverride?.Position ?? view?.Eye, Paused ? 0f : (float)delta);
        _world.SpineFigures.Gather(Root.World3D, Servers.Render);
        _world.ReferenceGrids.Gather(Root.World3D, Servers.Render);
        _world.Forests.Gather(Root.World3D);
    }

    // The 2D camera of the entities, once the frame's transforms are done.
    private void MoveCanvas(double delta)
    {
        if (_world is null)
            return;
        _camera2D ??= new EntityCamera2D(Root, _world);
        _camera2D.Update(Paused ? 0f : (float)delta);
    }

    // The sun and the moon of the entities. A game that starts paused has them too.
    private void MoveSun(double delta)
    {
        _days ??= new DayCycles(_world!);
        _days.Advance(_world!.HasResource<SceneEnvironment>() ? _world.Resource<SceneEnvironment>() : null, Paused ? 0f : delta);
    }

    // The clouds of an environment that is a resource.
    private void DriftClouds(double delta)
    {
        if (_world is not null && _world.HasResource<SceneEnvironment>())
            _world.Resource<SceneEnvironment>()?.Advance(delta);
    }

    // The entities' particles, once the frame's transforms are done: on the CPU now, on the GPU queued for the frame. While the tree is paused they
    // stand still but are still drawn.
    private void ProcessParticles(double delta)
    {
        if (_world is null)
            return;
        Particles(_world).Process(Paused ? 0f : (float)delta);
        _particles2D ??= new ParticleEmitters2D(Servers, _world);
        _particles2D.Process(Paused ? 0f : (float)delta);
    }

    // The pictures that entities draw of this world and of others, once all else in this one is where it belongs.
    private void ProcessViews(double delta)
    {
        if (_world is null)
            return;
        _views ??= new OffscreenViews(this, _world);
        _views.Process(Paused ? 0f : (float)delta);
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
        _world?.Surfs.Clear();
        _world?.Sprays.Clear();
        _world?.TreeInstances.Clear();
        _world?.Forests.Clear();
        _world?.LightProbeBakes.Clear();
        _world?.UiPages.Close();
        _world?.MusicPlayers.Clear();
        _world?.SpineFigures.Clear();
        _world?.ReferenceGrids.Clear();
        ReleaseEntityScene();
        _world?.Streaming.Dispose();
        _world?.Dispose();
        _world = null;
        _rebinding = null;
        _schedules = null;
    }
}
