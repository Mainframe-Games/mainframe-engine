namespace MainframeEngine;

/// <summary>
/// Runs the frame of a game (Godot's <c>SceneTree</c>, without nodes): the systems of its <see cref="World"/>, the current scene, the servers, timers, tweens and input.
/// <see cref="Engine"/> owns one and calls <see cref="Tick"/> once per frame; tests and tools can create their own.
/// </summary>
/// <remarks>
/// <para>One <see cref="Tick"/>:</para>
/// <list type="number">
/// <item>Fixed physics steps: <c>accumulator += min(dt, <see cref="MaxFrameDelta"/>)</c>, then up to
/// <see cref="MaxPhysicsStepsPerFrame"/> steps of <c>1 / <see cref="PhysicsTicksPerSecond"/></c>, each running
/// <see cref="Ecs.Schedule.FixedUpdate"/> and the fixed-step servers. The leftover fraction is <see cref="PhysicsInterpolationFraction"/>.</item>
/// <item>A scene change that waits, the tree's timers and tweens, then <see cref="Ecs.Schedule.Update"/>.</item>
/// <item>Deferred calls.</item>
/// <item><see cref="Ecs.Schedule.PostUpdate"/>, the transforms of the frame, and <see cref="Ecs.Schedule.Extract"/>.</item>
/// <item>Per-frame servers.</item>
/// </list>
/// <para>Steady-state ticks do not allocate. Not thread-safe: use from one thread.</para>
/// </remarks>
public sealed partial class SceneTree
{
    private readonly List<DeferredCall> _deferred = [];
    private readonly List<SceneTreeTimer> _timers = [];

    private double _accumulator;
    private bool _inTick;
    private bool _shutDown;
    private volatile int _threadId = Environment.CurrentManagedThreadId; // the thread that last ran (or created) this tree
    private volatile bool _localeChangePending;

    public SceneTree(ServerRegistry? servers = null)
    {
        Servers = servers ?? new ServerRegistry();
        Input = new InputState(this);
        Root = new SceneViewport { Tree = this };
        Localization.Tr.Track(this); // M9: pages and overlays show the new language when the locale changes
    }

    /// <summary>The root viewport, which the window shows; holds the default <see cref="World3D"/> and <see cref="World2D"/>.</summary>
    public SceneViewport Root { get; }

    /// <summary>Engine servers: rendering, physics, navigation, audio, UI.</summary>
    public ServerRegistry Servers { get; }

    /// <summary>
    /// Render on demand (<see cref="EngineOptions.RenderOnDemand"/>): ask for frames from any thread while the engine only
    /// renders when something changed.
    /// </summary>
    public FrameRequests Frames { get; } = new();

    /// <summary>
    /// Polled input and <see cref="InputMap"/> actions for this tree, fed by <see cref="PushInput"/> (the engine's tree
    /// is also <see cref="MainframeEngine.Input.Current"/>).
    /// </summary>
    public InputState Input { get; }

    /// <summary>True while <see cref="Ecs.Schedule.FixedUpdate"/> and the fixed-step servers run.</summary>
    public bool IsInPhysicsStep { get; private set; }

    /// <summary>Stands still what the game does: <see cref="Ecs.Schedule.FixedUpdate"/>, <see cref="Ecs.Schedule.Update"/>, animations, particles and the fixed-step servers (physics).</summary>
    public bool Paused { get; set; }

    /// <summary>Fixed physics rate (default 60 Hz).</summary>
    public int PhysicsTicksPerSecond
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 60;

    /// <summary>At most this many physics steps run per frame; the rest of the backlog is dropped.</summary>
    public int MaxPhysicsStepsPerFrame
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 5;

    /// <summary>Frame deltas are clamped to this (seconds) before feeding the physics accumulator.</summary>
    public double MaxFrameDelta { get; set; } = 0.25;

    /// <summary>
    /// How far (0..1) the current frame is between the last physics step and the next, for interpolating
    /// physics-driven visuals.
    /// </summary>
    public float PhysicsInterpolationFraction { get; private set; }

    /// <summary>
    /// Delta time (seconds) <see cref="Tick"/> gave <see cref="Ecs.Schedule.Update"/> for the frame being (or last) processed: the frame's
    /// delta minus the physics time it dropped (see <see cref="Tick"/>), times <see cref="TimeScale"/>.
    /// </summary>
    public double ProcessDeltaTime { get; private set; }

    /// <summary>
    /// How fast game time runs against real time (Godot's <c>Engine.time_scale</c>; default 1). It multiplies the delta
    /// given to systems (<see cref="ScheduleTime"/>), the physics servers' step, the tree's
    /// timers (<see cref="CreateTimer"/>, <see cref="Ecs.Countdown"/>) and tweens. The number of physics steps per real second
    /// stays <see cref="PhysicsTicksPerSecond"/>, so at 8 each step simulates 8 times as long (as in Godot, less precise).
    /// Audio is not scaled. 0 freezes game time.
    /// </summary>
    public float TimeScale
    {
        get;
        set
        {
            if (!(value >= 0f) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "TimeScale must be a finite number ≥ 0.");
            field = value;
        }
    } = 1f;

    /// <summary>The delta of one physics step in game time: <c>TimeScale / PhysicsTicksPerSecond</c> (Godot's <c>get_physics_process_delta_time</c>).</summary>
    public double PhysicsDeltaTime => TimeScale / (double)PhysicsTicksPerSecond;

    /// <summary>
    /// The clock of the game: the seconds that <see cref="Ecs.Schedule.Update"/> was given since the tree began, scaled by <see cref="TimeScale"/>. It stands
    /// still while the game is <see cref="Paused"/>. Systems have it as <see cref="ScheduleTime.Elapsed"/>.
    /// </summary>
    public double GameSeconds { get; private set; }

    /// <summary>The same for the fixed steps: what <see cref="Ecs.Schedule.FixedUpdate"/> was given.</summary>
    public double FixedSeconds { get; private set; }

    // How often each ran, which is ScheduleTime.Tick.
    private ulong GameFrames { get; set; }

    private ulong FixedSteps { get; set; }

    /// <summary>Frames processed by <see cref="Tick"/>.</summary>
    public ulong ProcessFrames { get; private set; }

    /// <summary>Fixed physics steps run so far.</summary>
    public ulong PhysicsFrames { get; private set; }

    /// <summary>Wall time of what the last frame ran before the transforms: timers, tweens, overlays and <see cref="Ecs.Schedule.Update"/>, seconds (Godot's <c>TIME_PROCESS</c> monitor).</summary>
    public double ProcessSeconds { get; private set; }

    /// <summary>The wrap period of <see cref="ShaderTime"/>, in seconds.</summary>
    public const double ShaderTimePeriod = 3600.0;

    /// <summary>
    /// The clock shaders animate with (<c>frame.clip.z</c>: water flow, wind, waves): seconds, wrapping every
    /// <see cref="ShaderTimePeriod"/>. The engine (and <see cref="HeadlessHost"/>) advances it by the frame's delta
    /// before the tree ticks, so in every system it is the value this frame renders
    /// with (<see cref="Ecs.Ocean"/>'s wave queries match the drawn sea).
    /// </summary>
    public double ShaderTime { get; private set; }

    /// <summary>Advances <see cref="ShaderTime"/> by <paramref name="delta"/> seconds.</summary>
    internal void AdvanceShaderTime(double delta) => ShaderTime = (ShaderTime + delta) % ShaderTimePeriod;

    /// <summary>Wall time of the last frame's physics steps (systems and simulation), seconds (<c>TIME_PHYSICS_PROCESS</c>).</summary>
    public double PhysicsProcessSeconds { get; private set; }

    /// <summary>True while <see cref="Tick"/> runs.</summary>
    public bool IsTicking => _inTick;

    /// <summary>Raised at the start of each frame's process step.</summary>
    public event Action? ProcessFrame;

    /// <summary>Raised at the start of each fixed physics step.</summary>
    public event Action? PhysicsFrame;

    /// <summary>The network's share, before <see cref="ProcessFrame"/>. It writes entities and calls what a game's systems may do too, so it need not wait for the <see cref="RenderLane"/>.</summary>
    internal event Action? NetworkFrame;

    /// <summary>
    /// Raised after <see cref="Localization.Tr.SetLocale"/>, once pages and overlays show the new language (at the end of the
    /// frame when the locale changed during <see cref="Tick"/>).
    /// </summary>
    public event Action? LocaleChanged;

    /// <summary>
    /// Code reload: removes this tree's event handlers whose code lives in <paramref name="assembly"/> (an unloading game
    /// assembly), which would otherwise keep the assembly alive for as long as the tree lives.
    /// </summary>
    internal void ReleaseCodeOf(System.Reflection.Assembly assembly)
    {
        ProcessFrame = CodeReload.Without(ProcessFrame, assembly, "SceneTree.ProcessFrame");
        PhysicsFrame = CodeReload.Without(PhysicsFrame, assembly, "SceneTree.PhysicsFrame");
        LocaleChanged = CodeReload.Without(LocaleChanged, assembly, "SceneTree.LocaleChanged");
    }

    // ------------------------------------------------------------------------------------------------
    // Scenes
    // ------------------------------------------------------------------------------------------------

    // Godot's SceneTree::process: the message queue flush, then _flush_scene_change, then timers.
    private void FlushPendingScene()
    {
        if (_pendingEntityScene is null)
            return;
        FlushDeferred();
        if (_pendingEntityScene is not { } scene) // (a deferred call may have changed it again)
            return;
        _pendingEntityScene = null;
        RenderLane.Join();
        ChangeSceneNow(scene);
    }

    /// <summary>
    /// Loads a scene by path or UID (<see cref="ResourceLoader"/>) and makes it current (<see cref="ChangeScene(EntityScene)"/>). The tree holds the
    /// loader reference (and so the scene's external resources) until the scene is replaced or unloaded.
    /// </summary>
    public void ChangeSceneToFile(string pathOrUid) => ChangeScene(ResourceLoader.Load<EntityScene>(pathOrUid));

    /// <summary>Frees the current scene (and cancels an asynchronous scene change in progress).</summary>
    public void UnloadCurrentScene()
    {
        CancelSceneLoad();
        DespawnEntityScene();
    }

    // ------------------------------------------------------------------------------------------------
    // Frame
    // ------------------------------------------------------------------------------------------------

    /// <summary>Runs one frame: physics steps, timers and systems, deferred calls, transforms, servers.</summary>
    public void Tick(in GameTime gameTime)
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        if (_inTick)
            throw new InvalidOperationException("SceneTree.Tick is not re-entrant.");
        using var tickScope = EngineMarkers.TreeTick.Auto();

        // M9: a locale change made on another thread is applied here, on the tree's own thread.
        _threadId = Environment.CurrentManagedThreadId;
        if (_sceneLoad is not null || _parts.Count > 0 || _retiredLoads.Count > 0)
        {
            RenderLane.Join();
            using var loadScope = EngineMarkers.SceneLoad.Auto();
            AdvanceSceneLoads(); // ADR 0183: an asynchronous scene change enters here, before anything processes
        }
        if (_localeChangePending)
        {
            _localeChangePending = false;
            RenderLane.Join();
            PropagateLocaleChanged();
        }

        _inTick = true;
        try
        {
            if (StandsStill)
            {
                RenderLane.Join();
                ShowHeldFrame(gameTime);
                return;
            }

            if (_held)
                _heldSteps--;
            if (_world is not null)
            {
                _world.Streaming.Advance();
                SyncScenery(_world); // there before the first step of physics
            }

            var step = 1.0 / PhysicsTicksPerSecond;
            var clamped = Math.Clamp(gameTime.DeltaTime, 0f, MaxFrameDelta);
            var dropped = gameTime.DeltaTime - clamped;
            _accumulator += clamped;

            // A tolerance so a frame delta equal to the step (fixed-delta runs) always steps exactly once.
            var tolerance = step * 1e-6;
            var steps = 0;
            var paused = Paused;
            var physicsStart = System.Diagnostics.Stopwatch.GetTimestamp();
            while (_accumulator + tolerance >= step && steps < MaxPhysicsStepsPerFrame)
            {
                RunPhysicsStep(PhysicsDeltaTime); // the step count follows real time; each step's length, game time
                _accumulator = Math.Max(0, _accumulator - step);
                steps++;
            }

            if (_accumulator + tolerance >= step)
            {
                // Spiral-of-death guard: drop the backlog (whole steps; the remainder stays for interpolation).
                var backlog = Math.Floor((_accumulator + tolerance) / step) * step;
                dropped += backlog;
                _accumulator = Math.Max(0, _accumulator - backlog);
            }
            PhysicsProcessSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(physicsStart).TotalSeconds;
            PhysicsInterpolationFraction = (float)Math.Clamp(_accumulator / step, 0, 1);
            if (!paused)
                _world?.StepFraction = PhysicsInterpolationFraction;

            // Godot's rule (main.cpp, Main::iteration): process sees the frame's time minus the physics steps it dropped, so a
            // long hitch (a load, the first frame) reads as at most the steps physics ran, not the whole stall.
            var processTime = gameTime;
            processTime.DeltaTime = Math.Max(0, gameTime.DeltaTime - dropped) * TimeScale;
            ProcessDeltaTime = processTime.DeltaTime;
            using (EngineMarkers.Deferred.Auto())
                FlushDeferred(); // Godot's process: the message queue flushes first (calls queued by input)
            var processStart = System.Diagnostics.Stopwatch.GetTimestamp();
            using (EngineMarkers.Process.Auto())
            {
                RunProcess(processTime);
                ProcessOverlays(processTime.DeltaTime);
                _rebinding?.Process(processTime.DeltaTime);
            }

            if (!Paused)
            {
                GameSeconds += processTime.DeltaTime;
                GameFrames++;
                RunSchedule(Ecs.Schedule.Update, processTime.DeltaTime);
                RenderLane.JoinAfterUpdate(); // from here on, what the last frame reads is written for the next (ADR 0437)
                DriftClouds(processTime.DeltaTime);
            }

            RenderLane.Join();
            ProcessSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(processStart).TotalSeconds;
            using (EngineMarkers.Deferred.Auto())
                FlushDeferred();
            using (EngineMarkers.TransformSync.Auto())
            {
                PostUpdateWorld(processTime.DeltaTime);
                RunSchedule(Ecs.Schedule.Extract, processTime.DeltaTime);
                MoveCanvas(processTime.DeltaTime);
                GatherLighting(processTime.DeltaTime);
                ProcessParticles(processTime.DeltaTime);
                ProcessViews(processTime.DeltaTime);
            }

            _world?.UiPages.Show(this);
            ShowWorldToServers(); // the navigation maps are synced per frame while nothing steps: paused
            var frameServers = Servers.FrameServers;
            var frameMarkers = Servers.FrameServerMarkers;
            for (var i = 0; i < frameServers.Length; i++)
            {
                using var serverScope = frameMarkers[i].Auto(); // G10: one scope per frame server, named by its type
                frameServers[i].Process(processTime);
            }

            ProcessFrames++;
        }
        finally
        {
            _inTick = false;
        }
    }

    private void RunPhysicsStep(double delta)
    {
        using var stepScope = EngineMarkers.PhysicsStep.Auto();
        IsInPhysicsStep = true;
        try
        {
            RunPhysicsStepCore(delta);
        }
        finally
        {
            IsInPhysicsStep = false;
        }
    }

    private void RunPhysicsStepCore(double delta)
    {
        if (PhysicsFrame is { } physicsFrame)
        {
            RenderLane.Join(); // a game's own code may change anything, here and in the calls, timers and tweens below
            physicsFrame.Invoke();
        }

        var paused = Paused;
        FlushDeferred(); // Godot's physics_process: the message queue flushes before timers
        UpdateTimers(delta, physics: true);
        UpdateTweens(delta, physics: true);

        // TimeScale 0: no game time passes, so nothing steps.
        if (!paused && delta > 0f)
        {
            Animate(delta, fixedStep: true);
            SortNearby();
            FixedSeconds += delta;
            FixedSteps++;
            RunSchedule(Ecs.Schedule.FixedUpdate, delta);
            _world?.Walkers.Drive(this, (float)delta);
            Float(delta);
            var fixedServers = Servers.FixedStepServers;
            var fixedMarkers = Servers.FixedStepServerMarkers;
            ShowWorldToServers();
            for (var i = 0; i < fixedServers.Length; i++)
            {
                using var serverScope = fixedMarkers[i].Auto(); // "PhysicsServer3D.FixedStep", ...
                fixedServers[i].FixedStep(delta);
            }
        }

        PhysicsFrames++;
    }

    // Bodies in water, before the physics takes their velocities.
    private void Float(double delta)
    {
        if (_world is null || Root.World3D is not { PhysicsSpace: { } space } world3D)
            return;
        _world.Floaters.Drive(world3D.Water, world3D.OriginCell, -space.Gravity.Y, (float)delta);
    }

    private void ShowWorldToServers()
    {
        if (_world is null)
            return;
        if (Servers.Get<PhysicsServer3D>() is { } physics3D)
            physics3D.Tree = this;
        if (Servers.Get<PhysicsServer2D>() is { } physics2D)
            physics2D.Tree = this;
        if (Servers.Get<NavigationServer2D>() is { } navigation2D)
            navigation2D.Tree = this;
        if (Servers.Get<NavigationServer3D>() is { } navigation3D)
            navigation3D.Tree = this;
    }

    private void RunProcess(in GameTime gameTime)
    {
        NetworkFrame?.Invoke();
        if (ProcessFrame is { } processFrame)
        {
            RenderLane.Join();
            processFrame.Invoke();
        }

        FlushPendingScene();
        UpdateTimers(gameTime.DeltaTime, physics: false);
        UpdateTweens(gameTime.DeltaTime, physics: false);
    }

    /// <summary>
    /// Routes an input event: the overlays the engine shows, then the <see cref="IInputServer"/>s (the game UI). The first that
    /// takes it ends its way, and it counts as handled. One that nobody handled reaches the systems as <see cref="ActionInput"/>s,
    /// unless the tree is paused. Returns true if the event was handled.
    /// </summary>
    public bool PushInput(InputEvent inputEvent)
    {
        ArgumentNullException.ThrowIfNull(inputEvent);
        var first = _actionInputs.Count;
        var forSystems = _world is not null && !Paused;
        _inputDepth++;
        try
        {
            var handled = DispatchInput(inputEvent);
            for (var i = first; i < _actionInputs.Count && forSystems && !handled; i++)
                _world?.SendEvent(_actionInputs[i]);
            return handled;
        }
        finally
        {
            _inputDepth--;
            _actionInputs.RemoveRange(first, _actionInputs.Count - first);
        }
    }

    // The actions that the events being dispatched pressed or released; those of a nested one come last, and are gone before the outer one goes on.
    private readonly List<ActionInput> _actionInputs = [];

    // Input dispatches running (PushInput can nest: a handler may push an event); scene changes made inside wait.
    private int _inputDepth;

    private bool DispatchInput(InputEvent inputEvent)
    {
        // Polled state sees every event, even ones the UI consumes below, so a released key never sticks.
        Input.ProcessEvent(inputEvent, _actionInputs);
        Recorder?.ObserveInput(inputEvent); // before the UI can consume it: menus clicked while recording are still play
        if (PushInputToOverlays(inputEvent) || _rebinding?.Handle(inputEvent) == true)
            return true;
        foreach (var server in Servers.InputServers)
        {
            if (server.HandleInput(inputEvent))
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------
    // Deferred calls
    // ------------------------------------------------------------------------------------------------

    private readonly record struct DeferredCall(Action? Action, Action<object?>? StateAction, object? State)
    {
        public void Invoke()
        {
            if (Action is not null)
                Action();
            else
                StateAction!(State);
        }
    }

    /// <summary>Queues <paramref name="action"/> for the end of the current (or next) frame.</summary>
    public void CallDeferred(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _deferred.Add(new DeferredCall(action, null, null));
    }

    /// <summary>Allocation-free form of <see cref="CallDeferred(Action)"/> for static lambdas.</summary>
    public void CallDeferred(Action<object?> action, object? state)
    {
        ArgumentNullException.ThrowIfNull(action);
        _deferred.Add(new DeferredCall(null, action, state));
    }

    /// <summary>
    /// Runs queued deferred calls, including ones queued while flushing. <see cref="Tick"/> does so before timers in every
    /// physics step, before the frame's process, before a scene change that waits, and after the systems.
    /// </summary>
    public void FlushDeferred()
    {
        const int maxCallsPerFlush = 1_000_000;
        if (_deferred.Count > 0)
            RenderLane.Join();

        // A call that throws is dropped with the ones before it, so the exception surfaces once instead of every
        // following frame re-running what already ran.
        var i = 0;
        try
        {
            for (; i < _deferred.Count; i++)
            {
                if (i == maxCallsPerFlush)
                    throw new InvalidOperationException("Deferred calls keep re-queueing themselves.");
                _deferred[i].Invoke();
            }
        }
        finally
        {
            _deferred.RemoveRange(0, Math.Min(i + 1, _deferred.Count));
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Timers
    // ------------------------------------------------------------------------------------------------

    private readonly List<Tween> _tweens = [];
    private readonly List<Tween> _tweensStepping = [];

    /// <summary>Tweens alive in this tree (tests, diagnostics).</summary>
    public int TweenCount => _tweens.Count;

    /// <summary>A new <see cref="Tween"/> stepped by this tree (Godot's <c>SceneTree.create_tween</c>; unbound).</summary>
    public Tween CreateTween()
    {
        var tween = new Tween(this);
        _tweens.Add(tween);
        return tween;
    }

    // Godot's SceneTree::process_tweens: after timers, in creation order; finished or killed tweens leave the list.
    private void UpdateTweens(double delta, bool physics)
    {
        if (_tweens.Count == 0)
            return;
        RenderLane.Join();
        _tweensStepping.Clear();
        _tweensStepping.AddRange(_tweens);
        var mode = physics ? Tween.TweenProcessMode.Physics : Tween.TweenProcessMode.Idle;
        foreach (var tween in _tweensStepping)
        {
            if (tween.ProcessMode != mode || (tween.IsValid() && !tween.CanProcess(Paused)))
                continue;
            if (!tween.Step(delta))
                _tweens.Remove(tween);
        }
    }

    /// <summary>
    /// A one-shot timer owned by the tree (Godot's <c>create_timer</c>): <see cref="SceneTreeTimer.Timeout"/>
    /// fires after <paramref name="seconds"/>. Paused with the tree unless <paramref name="processAlways"/>.
    /// </summary>
    public SceneTreeTimer CreateTimer(double seconds, bool processAlways = true, bool processInPhysics = false)
    {
        var timer = new SceneTreeTimer(seconds, processAlways, processInPhysics);
        _timers.Add(timer);
        return timer;
    }

    private void UpdateTimers(double delta, bool physics)
    {
        for (var i = _timers.Count - 1; i >= 0; i--)
        {
            if (i >= _timers.Count)
                continue;
            var timer = _timers[i];
            if (timer.ProcessInPhysics != physics || (Paused && !timer.ProcessAlways))
                continue;
            timer.TimeLeft -= delta;
            if (timer.TimeLeft >= Ecs.Countdown.Rounding)
                continue;
            _timers.RemoveAt(i);
            timer.TimeLeft = 0;
            RenderLane.Join();
            timer.RaiseTimeout();
        }
    }

    /// <summary>
    /// Unloads the scene and disposes the <see cref="World"/>, so servers and GPU resources are released. The tree
    /// cannot be used afterwards. Called by <see cref="Engine"/> on close.
    /// </summary>
    public void Shutdown()
    {
        if (_shutDown)
            return;

        ShutdownSceneLoads();
        CloseOverlays();
        DropPendingEntityScene();
        FlushDeferred();
        _timers.Clear();
        DisposeWorld();
        _shutDown = true;
        Localization.Tr.Untrack(this);
    }

    /// <summary>
    /// The locale changed (<see cref="Localization.Tr"/>): the overlays show the new language, then <see cref="LocaleChanged"/>.
    /// Deferred to the end of the frame while ticking, and to the next <see cref="Tick"/> when the locale changed on another
    /// thread than the one that created the tree.
    /// </summary>
    internal void OnLocaleChanged()
    {
        if (_shutDown)
            return;
        if (Environment.CurrentManagedThreadId != _threadId)
        {
            _localeChangePending = true;
            return;
        }

        if (_inTick)
        {
            CallDeferred(static state => ((SceneTree)state!).PropagateLocaleChanged(), this);
            return;
        }

        PropagateLocaleChanged();
    }

    private void PropagateLocaleChanged()
    {
        if (_shutDown)
            return;
        RetranslateOverlays();
        LocaleChanged?.Invoke();
    }
}

/// <summary>A one-shot timer from <see cref="SceneTree.CreateTimer"/>.</summary>
public sealed class SceneTreeTimer
{
    internal SceneTreeTimer(double seconds, bool processAlways, bool processInPhysics)
    {
        TimeLeft = seconds;
        ProcessAlways = processAlways;
        ProcessInPhysics = processInPhysics;
    }

    /// <summary>Seconds until <see cref="Timeout"/>.</summary>
    public double TimeLeft { get; set; }

    public bool ProcessAlways { get; }
    public bool ProcessInPhysics { get; }

    public event Action? Timeout;

    internal void RaiseTimeout() => Timeout?.Invoke();
}
