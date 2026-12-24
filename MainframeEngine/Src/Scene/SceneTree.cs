namespace MainframeEngine;

/// <summary>
/// Owns the root <see cref="SceneViewport"/> and runs the frame for every node inside it (Godot's
/// <c>SceneTree</c>). <see cref="Engine"/> owns one and calls <see cref="Tick"/> once per frame; tests and tools
/// can create their own.
/// </summary>
/// <remarks>
/// <para>One <see cref="Tick"/>:</para>
/// <list type="number">
/// <item>Fixed physics steps: <c>accumulator += min(dt, <see cref="MaxFrameDelta"/>)</c>, then up to
/// <see cref="MaxPhysicsStepsPerFrame"/> steps of <c>1 / <see cref="PhysicsTicksPerSecond"/></c>, each calling
/// <see cref="Node.OnPhysicsProcess"/> (priority, then tree order) and the fixed-step servers. The leftover
/// fraction is <see cref="PhysicsInterpolationFraction"/>.</item>
/// <item><see cref="Node.OnProcess"/> (priority, then tree order) and the tree's timers.</item>
/// <item>Deferred calls, then <see cref="Node.QueueFree"/> deletions.</item>
/// <item>Transform notifications for 2D/3D nodes whose global transform changed (server sync).</item>
/// <item>Per-frame servers.</item>
/// </list>
/// <para>Steady-state ticks do not allocate. Not thread-safe: use from one thread.</para>
/// </remarks>
public sealed partial class SceneTree
{
    private readonly Dictionary<NodeId, Node> _nodesById = [];
    private readonly NodeList _process = new(NodeListKind.Process);
    private readonly NodeList _physics = new(NodeListKind.Physics);
    private readonly NodeList _input = new(NodeListKind.Input);
    private readonly NodeList _unhandledInput = new(NodeListKind.UnhandledInput);
    private readonly Dictionary<string, SceneGroup> _groups = new(StringComparer.Ordinal);
    private readonly List<DeferredCall> _deferred = [];
    private readonly List<Node> _deleteQueue = [];
    private readonly List<ITransformNotifiable> _transformQueue = [];
    private readonly List<SceneTreeTimer> _timers = [];
    private readonly Stack<Node> _orderStack = new();
    private readonly List<Node[]> _callGroupBuffers = [];
    private int _callGroupDepth;

    private int _structureVersion;
    private int _treeOrderVersion = -1;
    private double _accumulator;
    private bool _inTick;
    private bool _shutDown;
    private volatile int _threadId = Environment.CurrentManagedThreadId; // the thread that last ran (or created) this tree
    private volatile bool _localeChangePending;

    public SceneTree(ServerRegistry? servers = null)
    {
        Servers = servers ?? new ServerRegistry();
        Input = new InputState(this);
        Root = new SceneViewport(isTreeRoot: true) { Name = "root" };
        Root.PropagateEnterTree(this, null, 0);
        Root.PropagateReady();
        Localization.Tr.Track(this); // M9: re-translate nodes when the locale changes
    }

    /// <summary>The root viewport (<c>/root</c>); holds the default <see cref="World3D"/> and <see cref="World2D"/>.</summary>
    public SceneViewport Root { get; }

    /// <summary>Engine servers (rendering now; physics, audio and UI in later milestones).</summary>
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

    /// <summary>True while <see cref="Node.OnPhysicsProcess"/> callbacks and the fixed-step servers run.</summary>
    public bool IsInPhysicsStep { get; private set; }

    /// <summary>
    /// The scene set with <see cref="ChangeScene(Node)"/>, a child of <see cref="Root"/>. Assignable as in Godot: the
    /// node must be a child of <see cref="Root"/> (or null), and the scene it replaces is not freed, so the next
    /// <see cref="ChangeScene(Node)"/> frees the new one instead (a test harness hands "current" to a scene it stood up).
    /// </summary>
    public Node? CurrentScene
    {
        get => _currentScene;
        set
        {
            if (value is not null && !ReferenceEquals(value.Parent, Root))
                throw new InvalidOperationException("SceneTree.CurrentScene must be a child of SceneTree.Root (or null).");
            _currentScene = value;
        }
    }

    private Node? _currentScene;

    /// <summary>Pauses <see cref="ProcessMode.Pausable"/> nodes and the fixed-step servers (physics).</summary>
    public bool Paused { get; set; }

    /// <summary>
    /// Edit mode (the editor, Godot's editor hint): only nodes whose type is marked <see cref="ToolAttribute"/>
    /// (<see cref="Node.IsTool"/>) run <see cref="Node.OnProcess"/>, <see cref="Node.OnPhysicsProcess"/>,
    /// <see cref="Node.OnInput"/> and <see cref="Node.OnUnhandledInput"/>, and the fixed-step servers (physics) do not
    /// step — worlds exist for rendering, picking and gizmos but nothing simulates. Lifecycle callbacks
    /// (enter/ready/exit), deferred calls, frees, transform sync and frame servers run as usual.
    /// </summary>
    public bool EditMode { get; set; }

    /// <summary>
    /// In <see cref="EditMode"/>: the types whose own callbacks are scripts (the editor passes the game's code), which do not
    /// run unless the type is <see cref="ToolAttribute">[Tool]</see> (Godot's editor rule, ADR 0127): lifecycle callbacks
    /// fall back to the nearest non-script base type's, <c>OnDraw</c> is skipped. Null (default): every callback runs.
    /// </summary>
    public Func<Type, bool>? EditModeScripts { get; set; }

    // Sub-viewports inside the tree whose Simulation is set (the editor's Simulate, G7.5).
    private readonly List<SubViewport> _simulations = [];
    private int _runningSimulations;

    /// <summary>True while a sub-viewport of the tree simulates (running or paused; the editor's Simulate, G7.5).</summary>
    public bool IsSimulating => _simulations.Count > 0;

    /// <summary>
    /// The first exception thrown by a simulated node's callback (or a physics signal, timer or deferred call while a
    /// simulation runs), caught so it does not escape <see cref="Tick"/>; the editor stops the simulation when it is set.
    /// Logged with the node's path and the throwing source line. Null when there is none; see <see cref="ClearSimulationFault"/>.
    /// </summary>
    public Exception? SimulationFault { get; private set; }

    /// <summary>Forgets <see cref="SimulationFault"/> (a new simulation starts clean).</summary>
    public void ClearSimulationFault() => SimulationFault = null;

    internal void UpdateSimulation(SubViewport viewport)
    {
        _simulations.Remove(viewport);
        if (viewport.Simulation != ViewportSimulation.None && ReferenceEquals(viewport.Tree, this))
            _simulations.Add(viewport);
        CountRunning();
    }

    internal void RemoveSimulation(SubViewport viewport)
    {
        if (_simulations.Remove(viewport))
            CountRunning();
    }

    private void CountRunning()
    {
        _runningSimulations = 0;
        foreach (var simulation in _simulations)
            if (simulation.Simulation == ViewportSimulation.Running)
                _runningSimulations++;
    }

    // Records an exception from simulated code (the first one is kept) with the throwing source line, for the Output link.
    internal void RecordSimulationFault(Exception exception, Node? node)
    {
        SimulationFault ??= exception;
        string? file = null;
        var line = 0;
        foreach (var frame in new System.Diagnostics.StackTrace(exception, fNeedFileInfo: true).GetFrames())
        {
            if (frame.GetFileName() is { Length: > 0 } name)
            {
                file = name;
                line = frame.GetFileLineNumber();
                break;
            }
        }

        var where = node is null ? "" : $" in {node.GetPath()}";
        var message = $"[Simulate] {exception.GetType().Name}{where}: {exception.Message}\n{exception.StackTrace}";
        if (file is not null)
            Log.Error(message, sourceFilePath: file, sourceLineNumber: line);
        else
            Log.Error(message);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void InvokeProcessGuarded(Node node, in GameTime gameTime)
    {
        try
        {
            node.InvokeProcess(gameTime);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
        {
            RecordSimulationFault(e, node);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void InvokePhysicsProcessGuarded(Node node, float delta)
    {
        try
        {
            node.InvokePhysicsProcess(delta);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
        {
            RecordSimulationFault(e, node);
        }
    }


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
    public float MaxFrameDelta { get; set; } = 0.25f;

    /// <summary>
    /// How far (0..1) the current frame is between the last physics step and the next, for interpolating
    /// physics-driven visuals.
    /// </summary>
    public float PhysicsInterpolationFraction { get; private set; }

    /// <summary>
    /// Delta time (seconds) <see cref="Tick"/> gave process callbacks for the frame being (or last) processed: the frame's
    /// delta minus the physics time it dropped (see <see cref="Tick"/>), times <see cref="TimeScale"/>.
    /// </summary>
    public float ProcessDeltaTime { get; private set; }

    /// <summary>
    /// How fast game time runs against real time (Godot's <c>Engine.time_scale</c>; default 1). It multiplies the delta
    /// given to <see cref="Node.OnProcess"/> and <see cref="Node.OnPhysicsProcess"/>, the physics servers' step, the tree's
    /// timers (<see cref="CreateTimer"/>, <see cref="Timer"/>) and tweens. The number of physics steps per real second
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
    public float PhysicsDeltaTime => (float)(TimeScale / (double)PhysicsTicksPerSecond);

    /// <summary>Frames processed by <see cref="Tick"/>.</summary>
    public ulong ProcessFrames { get; private set; }

    /// <summary>The procedural walkers that update together (G1g.2d), made by the first one to enter.</summary>
    internal LocomotionCrowd? LocomotionCrowd { get; set; }

    /// <summary>Skeleton poses the tree's animation players asked for, worked out together (#366).</summary>
    internal SkeletonPoseQueue? SkeletonPoses { get; set; }

    /// <summary>Fixed physics steps run so far.</summary>
    public ulong PhysicsFrames { get; private set; }

    /// <summary>Nodes currently inside the tree (including the root).</summary>
    public int NodeCount => _nodesById.Count;

    /// <summary>Wall time of the last frame's process callbacks, seconds (Godot's <c>TIME_PROCESS</c> monitor).</summary>
    public double ProcessSeconds { get; private set; }

    /// <summary>The wrap period of <see cref="ShaderTime"/>, in seconds.</summary>
    public const double ShaderTimePeriod = 3600.0;

    /// <summary>
    /// The clock shaders animate with (<c>frame.clip.z</c>: water flow, wind, waves): seconds, wrapping every
    /// <see cref="ShaderTimePeriod"/>. The engine (and <see cref="HeadlessHost"/>) advances it by the frame's delta
    /// before the tree ticks, so during <c>OnProcess</c> and <c>OnPhysicsProcess</c> it is the value this frame renders
    /// with (<see cref="Ocean3D"/>'s wave queries match the drawn sea).
    /// </summary>
    public double ShaderTime { get; private set; }

    /// <summary>Advances <see cref="ShaderTime"/> by <paramref name="delta"/> seconds.</summary>
    internal void AdvanceShaderTime(double delta) => ShaderTime = (ShaderTime + delta) % ShaderTimePeriod;

    /// <summary>Wall time of the last frame's physics steps (callbacks and simulation), seconds (<c>TIME_PHYSICS_PROCESS</c>).</summary>
    public double PhysicsProcessSeconds { get; private set; }

    /// <summary>True while <see cref="Tick"/> runs.</summary>
    public bool IsTicking => _inTick;

    /// <summary>Raised at the start of each frame's process step.</summary>
    public event Action? ProcessFrame;

    /// <summary>Raised at the start of each fixed physics step.</summary>
    public event Action? PhysicsFrame;

    /// <summary>Raised after a node entered the tree (before its <see cref="Node.OnEnterTree"/>).</summary>
    public event Action<Node>? NodeAdded;

    /// <summary>Raised when a node leaves the tree (after its <see cref="Node.OnExitTree"/>).</summary>
    public event Action<Node>? NodeRemoved;

    /// <summary>
    /// Raised after <see cref="Localization.Tr.SetLocale"/>, once every node in the tree has run
    /// <see cref="Node.OnLocaleChanged"/> (at the end of the frame when the locale changed during <see cref="Tick"/>).
    /// </summary>
    public event Action? LocaleChanged;

    /// <summary>
    /// Code reload: removes this tree's event handlers whose code lives in <paramref name="assembly"/> (an unloading game
    /// assembly) — a game node that subscribed to <see cref="LocaleChanged"/> and friends without unsubscribing would
    /// otherwise keep the assembly alive for as long as the (editor's) tree lives.
    /// </summary>
    internal void ReleaseCodeOf(System.Reflection.Assembly assembly)
    {
        ProcessFrame = CodeReload.Without(ProcessFrame, assembly, "SceneTree.ProcessFrame");
        PhysicsFrame = CodeReload.Without(PhysicsFrame, assembly, "SceneTree.PhysicsFrame");
        NodeAdded = CodeReload.Without(NodeAdded, assembly, "SceneTree.NodeAdded");
        NodeRemoved = CodeReload.Without(NodeRemoved, assembly, "SceneTree.NodeRemoved");
        LocaleChanged = CodeReload.Without(LocaleChanged, assembly, "SceneTree.LocaleChanged");
        // The callback lists' iteration snapshots still hold the nodes of the last frame (freed game nodes included).
        _process.ClearSnapshot();
        _physics.ClearSnapshot();
        _input.ClearSnapshot();
        _unhandledInput.ClearSnapshot();
    }

    /// <summary>The node with <paramref name="id"/> if it is inside this tree.</summary>
    public Node? Find(NodeId id) => _nodesById.GetValueOrDefault(id);

    // ------------------------------------------------------------------------------------------------
    // Scenes
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Replaces <see cref="CurrentScene"/> with <paramref name="scene"/> (added under <see cref="Root"/>). The
    /// old scene is freed. During a <see cref="Tick"/> or an input dispatch (<see cref="PushInput"/>, which runs outside
    /// the tick) the change waits for Godot's scene change flush: after the frame's process callbacks and its deferred
    /// calls, before timers. So a click handler never frees the scene, or builds the next one, while the UI is still
    /// dispatching that click, and the new scene first processes on the next frame (the click is no longer "just
    /// pressed"). Only the last change of a frame is applied; an earlier pending scene is freed without entering the tree.
    /// </summary>
    public void ChangeScene(Node scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        CancelSceneLoad(); // ADR 0183: the newer change wins over an asynchronous load still in progress
        if (!_inTick && _inputDepth == 0)
        {
            ChangeSceneNow(scene);
            return;
        }

        if (_pendingScene is { } replaced && !ReferenceEquals(replaced, scene))
            replaced.Free();
        DropPendingEntityScene();
        _pendingScene = scene;
    }

    // The scene a deferred ChangeScene will make current (Godot's pending_new_scene), applied by FlushPendingScene.
    private Node? _pendingScene;

    // Godot's SceneTree::process: _process, the message queue flush, then _flush_scene_change, then timers.
    private void FlushPendingScene()
    {
        if (_pendingScene is null && _pendingEntityScene is null)
            return;
        FlushDeferredCalls();
        if (_pendingScene is { } scene) // (a deferred call may have changed it again)
        {
            _pendingScene = null;
            ChangeSceneNow(scene);
        }
        else if (_pendingEntityScene is { } entities)
        {
            _pendingEntityScene = null;
            ChangeSceneNow(entities);
        }
    }

    /// <summary>Instantiates <paramref name="scene"/> and makes it the current scene.</summary>
    public void ChangeScene(PackedScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ChangeScene(scene.Instantiate());
    }

    /// <summary>
    /// Loads a scene by path or UID (<see cref="ResourceLoader"/>) and makes it current. The tree holds the
    /// loader reference (and so the scene's external resources) until the scene is replaced or unloaded. A file of
    /// entities is <see cref="ChangeScene(EntityScene)"/>.
    /// </summary>
    public void ChangeSceneToFile(string pathOrUid)
    {
        if (ResourceLoader.IsEntityScene(pathOrUid))
        {
            ChangeScene(ResourceLoader.Load<EntityScene>(pathOrUid));
            return;
        }

        var scene = ResourceLoader.Load<PackedScene>(pathOrUid);
        Node root;
        try
        {
            root = scene.Instantiate();
        }
        catch
        {
            scene.Release();
            throw;
        }

        ChangeScene(root);
        _currentSceneResources.Add((root, scene));
    }

    /// <summary>Frees the current scene, of nodes or of entities (and cancels an asynchronous scene change in progress).</summary>
    public void UnloadCurrentScene()
    {
        CancelSceneLoad();
        FreeCurrentScene();
    }

    private void FreeCurrentScene()
    {
        CurrentScene?.Free();
        CurrentScene = null;
        ReleaseSceneResources();
        DespawnEntityScene();
    }

    // Loader references taken by ChangeSceneToFile, released once their scene root is gone.
    private readonly List<(Node Root, PackedScene Scene)> _currentSceneResources = [];

    private void ReleaseSceneResources()
    {
        for (var i = _currentSceneResources.Count - 1; i >= 0; i--)
        {
            var (root, scene) = _currentSceneResources[i];
            if (!root.IsFreed)
                continue;
            _currentSceneResources.RemoveAt(i);
            if (scene.ReferenceCount > 0)
                scene.Release();
        }
    }

    private void ChangeSceneNow(Node scene)
    {
        if (_pendingScene is { } pending && !ReferenceEquals(pending, scene))
            pending.Free(); // an immediate change outranks one still waiting for the frame
        _pendingScene = null;
        DropPendingEntityScene();
        FreeCurrentScene();
        Root.AddChild(scene);
        CurrentScene = scene;
    }

    // ------------------------------------------------------------------------------------------------
    // Frame
    // ------------------------------------------------------------------------------------------------

    /// <summary>Runs one frame: physics steps, process, deferred calls and frees, transform sync, servers.</summary>
    public void Tick(in GameTime gameTime)
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        if (_inTick)
            throw new InvalidOperationException("SceneTree.Tick is not re-entrant.");
        using var tickScope = EngineMarkers.TreeTick.Auto();

        // M9: a locale change made on another thread is applied here, on the tree's own thread.
        _threadId = Environment.CurrentManagedThreadId;
        if (_sceneLoad is not null || _retiredLoads.Count > 0 || _instanceLoads.Count > 0)
        {
            using var loadScope = EngineMarkers.SceneLoad.Auto();
            AdvanceSceneLoads(); // ADR 0183: an asynchronous scene change enters here, before anything processes
        }
        if (_localeChangePending)
        {
            _localeChangePending = false;
            PropagateLocaleChanged();
        }

        _inTick = true;
        try
        {
            if (_world is not null)
                SyncScenery(_world); // there before the first step of physics
            var step = 1.0 / PhysicsTicksPerSecond;
            var clamped = Math.Clamp(gameTime.DeltaTime, 0f, MaxFrameDelta);
            var dropped = (double)gameTime.DeltaTime - clamped;
            _accumulator += clamped;

            // A tolerance so a frame delta equal to the step (fixed-delta runs) always steps exactly once.
            var tolerance = step * 1e-6;
            var steps = 0;
            var paused = Paused;
            var stepServers = !paused && (!EditMode || _runningSimulations > 0); // G7.5: a running simulation steps in edit mode
            if (stepServers && _accumulator + tolerance >= step)
                foreach (var server in Servers.FixedStepServers)
                    server.BeforeFixedSteps();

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
            if (stepServers)
            {
                _world?.StepFraction = PhysicsInterpolationFraction;
                foreach (var server in Servers.FixedStepServers)
                    server.AfterFixedSteps(PhysicsInterpolationFraction);
            }

            // Godot's rule (main.cpp, Main::iteration): process sees the frame's time minus the physics steps it dropped, so a
            // long hitch (a load, the first frame) reads as at most the steps physics ran, not the whole stall.
            var processTime = gameTime;
            processTime.DeltaTime = (float)Math.Max(0, gameTime.DeltaTime - dropped) * TimeScale;
            ProcessDeltaTime = processTime.DeltaTime;
            using (EngineMarkers.Deferred.Auto())
                FlushDeferredCallsMaybeGuarded(); // Godot's process: the message queue flushes before the callbacks (calls queued by ready, input)
            var processStart = System.Diagnostics.Stopwatch.GetTimestamp();
            using (EngineMarkers.Process.Auto())
            {
                RunProcess(processTime);
                ProcessOverlays(processTime.DeltaTime);
                _rebinding?.Process(processTime.DeltaTime);
            }

            if (!Paused && !EditMode)
            {
                RunSchedule(Ecs.Schedule.Update, processTime.DeltaTime);
                DriftClouds(processTime.DeltaTime);
            }

            ProcessSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(processStart).TotalSeconds;
            using (EngineMarkers.Deferred.Auto())
                FlushDeferredMaybeGuarded();
            using (EngineMarkers.TransformSync.Auto())
            {
                PostUpdateWorld(processTime.DeltaTime);
                FlushTransformNotifications();
                RunSchedule(Ecs.Schedule.Extract, processTime.DeltaTime);
                MoveCanvas(processTime.DeltaTime);
                GatherLighting(processTime.DeltaTime);
                ProcessParticles(processTime.DeltaTime);
                ProcessViews(processTime.DeltaTime);
            }

            _world?.UiPages.Show(this);
            ShowWorldToServers(); // the navigation maps are synced per frame while nothing steps: paused, or in the editor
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

    private void RunPhysicsStep(float delta)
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

    private void RunPhysicsStepCore(float delta)
    {
        PhysicsFrame?.Invoke();

        var paused = Paused;
        var editMode = EditMode;
        Node? current = null; // G15: the node whose callback is running, for a crash report's exception filter
        try
        {
            if (_simulations.Count == 0)
            {
                // No simulation (every game, and the editor outside Simulate): the loop without the per-node G7.5 checks.
                foreach (var node in _physics.Snapshot(this))
                {
                    if (ReferenceEquals(node?.Tree, this) && !node.IsQueuedForDeletion && node.WantsPhysicsProcess && node.CanProcess(paused) &&
                        (!editMode || node.IsTool))
                    {
                        current = node;
                        node.InvokePhysicsProcess(delta);
                    }
                }
            }
            else
            {
                foreach (var node in _physics.Snapshot(this))
                {
                    if (ReferenceEquals(node?.Tree, this) && !node.IsQueuedForDeletion && node.WantsPhysicsProcess && node.CanProcess(paused) &&
                        (!editMode || node.RunsInEditMode))
                    {
                        current = node;
                        if (node.IsSimulated)
                            InvokePhysicsProcessGuarded(node, delta); // G7.5: game code in the editor never escapes Tick
                        else
                            node.InvokePhysicsProcess(delta);
                    }
                }
            }
        }
        catch (Exception e) when (CrashContext.NoteNode(current, NodeCallback.PhysicsProcess, e))
        {
            // Never reached: the filter only notes the node, before the stack unwinds (G15).
        }

        if (IsSimulating)
        {
            try
            {
                PhysicsStepTail(delta, paused, editMode);
            }
            catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
            {
                RecordSimulationFault(e, null); // a timer, tween, deferred call or physics signal of the simulation
            }
        }
        else
        {
            PhysicsStepTail(delta, paused, editMode);
        }

        PhysicsFrames++;
    }

    // Deferred calls and frees may run a simulation's game code (G7.5): guarded only while one exists.
    private void FlushDeferredCallsMaybeGuarded()
    {
        if (!IsSimulating)
        {
            FlushDeferredCalls();
            return;
        }

        try
        {
            FlushDeferredCalls();
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
        {
            RecordSimulationFault(e, null);
        }
    }

    private void FlushDeferredMaybeGuarded()
    {
        if (!IsSimulating)
        {
            FlushDeferred();
            return;
        }

        try
        {
            FlushDeferred();
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
        {
            RecordSimulationFault(e, null);
        }
    }

    private void PhysicsStepTail(float delta, bool paused, bool editMode)
    {
        FlushDeferredCalls(); // Godot's physics_process: the message queue flushes after the callbacks, before timers
        UpdateTimers(delta, physics: true);
        UpdateTweens(delta, physics: true);

        // TimeScale 0: no game time passes, so the physics servers don't step. In edit mode only a running simulation
        // steps them, and they step only its spaces (G7.5).
        if (!paused && !editMode && delta > 0f)
        {
            Animate(delta, fixedStep: true);
            RunSchedule(Ecs.Schedule.FixedUpdate, delta);
            _world?.Walkers.Drive(this, delta);
        }

        if (!paused && (!editMode || _runningSimulations > 0) && delta > 0f)
        {
            var fixedServers = Servers.FixedStepServers;
            var fixedMarkers = Servers.FixedStepServerMarkers;
            ShowWorldToServers();
            for (var i = 0; i < fixedServers.Length; i++)
            {
                using var serverScope = fixedMarkers[i].Auto(); // "PhysicsServer3D.FixedStep", ...
                fixedServers[i].FixedStep(delta);
            }
        }
    }

    // Entities have no moment in which they meet a server, as nodes do.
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
        ProcessFrame?.Invoke();

        var paused = Paused;
        var editMode = EditMode;
        Node? current = null; // G15: the node whose callback is running, for a crash report's exception filter
        try
        {
            if (_simulations.Count == 0)
            {
                // No simulation: the loop without the per-node G7.5 checks (ProcessTick10k).
                foreach (var node in _process.Snapshot(this))
                {
                    if (ReferenceEquals(node?.Tree, this) && !node.IsQueuedForDeletion && node.WantsProcess && node.CanProcess(paused) &&
                        (!editMode || node.IsTool))
                    {
                        current = node;
                        node.InvokeProcess(gameTime);
                    }
                }
            }
            else
            {
                foreach (var node in _process.Snapshot(this))
                {
                    if (ReferenceEquals(node?.Tree, this) && !node.IsQueuedForDeletion && node.WantsProcess && node.CanProcess(paused) &&
                        (!editMode || node.RunsInEditMode))
                    {
                        current = node;
                        if (node.IsSimulated)
                            InvokeProcessGuarded(node, gameTime);
                        else
                            node.InvokeProcess(gameTime);
                    }
                }
            }
        }
        catch (Exception e) when (CrashContext.NoteNode(current, NodeCallback.Process, e))
        {
            // Never reached: the filter only notes the node, before the stack unwinds (G15).
        }

        FlushPendingScene();
        if (IsSimulating)
        {
            try
            {
                UpdateTimers(gameTime.DeltaTime, physics: false);
                UpdateTweens(gameTime.DeltaTime, physics: false);
            }
            catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
            {
                RecordSimulationFault(e, null);
            }
        }
        else
        {
            UpdateTimers(gameTime.DeltaTime, physics: false);
            UpdateTweens(gameTime.DeltaTime, physics: false);
        }
    }

    /// <summary>
    /// Routes an input event: the <see cref="IInputServer"/>s first (the game UI — a consumed event stops there),
    /// then <see cref="Node.OnInput"/> then <see cref="Node.OnUnhandledInput"/>, each in reverse tree order,
    /// stopping once <see cref="SceneViewport.SetInputAsHandled"/> is called. Nodes that cannot process (pause) are
    /// skipped. An event that nobody handled reaches the systems as <see cref="ActionInput"/>s. Returns true if the event was handled.
    /// </summary>
    public bool PushInput(InputEvent inputEvent)
    {
        ArgumentNullException.ThrowIfNull(inputEvent);
        var first = _actionInputs.Count;
        var forSystems = _world is not null && !Paused && !EditMode; // as for a node, which gets none while it cannot process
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
        var paused = Paused;
        var editMode = EditMode;
        Root.BeginInput();

        if (PushInputToOverlays(inputEvent) || _rebinding?.Handle(inputEvent) == true)
        {
            Root.SetInputAsHandled();
            return true;
        }

        // Godot's _input stage for the nodes that ask for it (InputBeforeUi), then the UI, then everyone else.
        var nodes = _input.Snapshot(this);
        for (var i = nodes.Length - 1; i >= 0 && !Root.IsInputHandled; i--)
        {
            var node = nodes[i];
            if (ReferenceEquals(node?.Tree, this) && node.InputBeforeUi && node.WantsInput && node.CanProcess(paused) && (!editMode || node.IsTool))
                node.InvokeInput(inputEvent);
        }

        if (Root.IsInputHandled)
            return true;

        foreach (var server in Servers.InputServers)
        {
            if (server.HandleInput(inputEvent))
            {
                Root.SetInputAsHandled();
                return true;
            }
        }

        nodes = _input.Snapshot(this);
        for (var i = nodes.Length - 1; i >= 0 && !Root.IsInputHandled; i--)
        {
            var node = nodes[i];
            if (ReferenceEquals(node?.Tree, this) && !node.InputBeforeUi && node.WantsInput && node.CanProcess(paused) && (!editMode || node.IsTool))
                node.InvokeInput(inputEvent);
        }

        nodes = _unhandledInput.Snapshot(this);
        for (var i = nodes.Length - 1; i >= 0 && !Root.IsInputHandled; i--)
        {
            var node = nodes[i];
            if (ReferenceEquals(node?.Tree, this) && node.WantsUnhandledInput && node.CanProcess(paused) && (!editMode || node.IsTool))
                node.InvokeUnhandledInput(inputEvent);
        }

        return Root.IsInputHandled;
    }

    // ------------------------------------------------------------------------------------------------
    // Deferred calls and deletion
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

    internal void QueueDelete(Node node) => _deleteQueue.Add(node);

    /// <summary>
    /// Runs queued deferred calls only (including ones queued while flushing), as Godot's message queue flush does before
    /// process and after each physics step's callbacks; queued frees wait for <see cref="FlushDeferred"/>.
    /// </summary>
    private void FlushDeferredCalls()
    {
        var i = 0;
        var calls = 0;
        try
        {
            for (; i < _deferred.Count; i++)
            {
                if (++calls > 1_000_000)
                {
                    i = _deferred.Count - 1;
                    throw new InvalidOperationException("Deferred calls keep re-queueing themselves.");
                }

                _deferred[i].Invoke();
            }
        }
        catch (Exception e) when (CrashContext.NoteNode(DeferredNode(i), NodeCallback.Deferred, e))
        {
            // Never reached: the filter only notes the node, before the stack unwinds (G15).
        }
        finally
        {
            _deferred.RemoveRange(0, Math.Min(i + 1, _deferred.Count));
        }
    }

    // The node a deferred call belongs to (a lambda's target or the call's state), for a crash report.
    private Node? DeferredNode(int index) =>
        (uint)index < (uint)_deferred.Count ? _deferred[index].Action?.Target as Node ?? _deferred[index].State as Node : null;

    /// <summary>
    /// Runs queued deferred calls (including ones queued while flushing), then frees queued nodes; repeats
    /// until both queues are empty. <see cref="Tick"/> calls this after process; deferred calls also run before process and
    /// after each physics step's callbacks (Godot's message queue flushes).
    /// </summary>
    public void FlushDeferred()
    {
        const int maxCallsPerFlush = 1_000_000;
        var calls = 0;
        while (_deferred.Count > 0 || _deleteQueue.Count > 0)
        {
            // A call (or free) that throws is dropped with the ones before it, so the exception surfaces
            // once instead of every following frame re-running what already ran.
            var i = 0;
            try
            {
                for (; i < _deferred.Count; i++)
                {
                    if (++calls > maxCallsPerFlush)
                    {
                        i = _deferred.Count - 1;
                        throw new InvalidOperationException("Deferred calls keep re-queueing themselves.");
                    }

                    _deferred[i].Invoke();
                }
            }
            catch (Exception e) when (CrashContext.NoteNode(DeferredNode(i), NodeCallback.Deferred, e))
            {
                // Never reached: the filter only notes the node, before the stack unwinds (G15).
            }
            finally
            {
                _deferred.RemoveRange(0, Math.Min(i + 1, _deferred.Count));
            }

            i = 0;
            try
            {
                for (; i < _deleteQueue.Count; i++)
                {
                    var node = _deleteQueue[i];
                    if (!node.IsFreed)
                        node.Free();
                }
            }
            finally
            {
                _deleteQueue.RemoveRange(0, Math.Min(i + 1, _deleteQueue.Count));
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Groups
    // ------------------------------------------------------------------------------------------------

    private sealed class SceneGroup
    {
        public readonly List<Node> Nodes = [];
        public int SortedVersion = -1;
        public bool Dirty;
    }

    /// <summary>Nodes in <paramref name="group"/>, in tree order. The list is live: copy it before modifying the tree.</summary>
    public IReadOnlyList<Node> GetNodesInGroup(string group)
    {
        if (!_groups.TryGetValue(group, out var g))
            return [];
        SortGroup(g);
        return g.Nodes;
    }

    public bool HasGroup(string group) => _groups.TryGetValue(group, out var g) && g.Nodes.Count > 0;

    /// <summary>The first node in <paramref name="group"/> (tree order), or null.</summary>
    public Node? GetFirstNodeInGroup(string group)
    {
        var nodes = GetNodesInGroup(group);
        return nodes.Count > 0 ? nodes[0] : null;
    }

    /// <summary>Calls <paramref name="action"/> on every node in <paramref name="group"/> (tree order); safe if the action changes the tree.</summary>
    public void CallGroup(string group, Action<Node> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        CallGroup(group, action, static (node, a) => a(node));
    }

    /// <summary>Allocation-free <see cref="CallGroup(string, Action{Node})"/> with explicit state for static lambdas.</summary>
    public void CallGroup<TState>(string group, TState state, Action<Node, TState> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!_groups.TryGetValue(group, out var g) || g.Nodes.Count == 0)
            return;
        SortGroup(g);

        // Snapshot into a buffer per nesting depth (a callback may call CallGroup again), reused across frames.
        var count = g.Nodes.Count;
        var depth = _callGroupDepth++;
        if (depth == _callGroupBuffers.Count)
            _callGroupBuffers.Add([]);
        var buffer = _callGroupBuffers[depth];
        if (buffer.Length < count)
            _callGroupBuffers[depth] = buffer = new Node[Math.Max(count, buffer.Length * 2)];
        try
        {
            g.Nodes.CopyTo(buffer);
            for (var i = 0; i < count; i++)
            {
                var node = buffer[i];
                if (ReferenceEquals(node?.Tree, this) && node.IsInGroup(group))
                    action(node, state);
            }
        }
        finally
        {
            Array.Clear(buffer, 0, count);
            _callGroupDepth--;
        }
    }

    internal void AddToGroup(string group, Node node)
    {
        if (!_groups.TryGetValue(group, out var g))
            _groups[group] = g = new SceneGroup();
        g.Nodes.Add(node);
        g.Dirty = true;
    }

    internal void RemoveFromGroup(string group, Node node)
    {
        if (!_groups.TryGetValue(group, out var g))
            return;
        // Nodes usually leave in reverse order (bottom-up exit), so search from the end.
        var index = g.Nodes.LastIndexOf(node);
        if (index >= 0)
            g.Nodes.RemoveAt(index);
    }

    private void SortGroup(SceneGroup group)
    {
        if (!group.Dirty && group.SortedVersion == _structureVersion)
            return;
        EnsureTreeOrder();
        group.Nodes.Sort(TreeOrderComparer.Instance);
        group.Dirty = false;
        group.SortedVersion = _structureVersion;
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
    private void UpdateTweens(float delta, bool physics)
    {
        if (_tweens.Count == 0)
            return;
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
    public SceneTreeTimer CreateTimer(float seconds, bool processAlways = true, bool processInPhysics = false)
    {
        var timer = new SceneTreeTimer(seconds, processAlways, processInPhysics);
        _timers.Add(timer);
        return timer;
    }

    private void UpdateTimers(float delta, bool physics)
    {
        for (var i = _timers.Count - 1; i >= 0; i--)
        {
            if (i >= _timers.Count)
                continue;
            var timer = _timers[i];
            if (timer.ProcessInPhysics != physics || (Paused && !timer.ProcessAlways))
                continue;
            timer.TimeLeft -= delta;
            if (timer.TimeLeft > 0)
                continue;
            _timers.RemoveAt(i);
            timer.TimeLeft = 0;
            timer.RaiseTimeout();
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Node bookkeeping
    // ------------------------------------------------------------------------------------------------

    internal void OnNodeEntered(Node node)
    {
        if (!_nodesById.TryAdd(node.Id, node))
            throw new InvalidOperationException($"{node.Id} is already inside the tree.");

        UpdateCallbackLists(node);
        foreach (var group in node.Groups)
            AddToGroup(group.Name, node);
        if (node is ITransformNotifiable notifiable)
            notifiable.OnEnteredTree();
        if (_world is not null)
            AddEntity(node);
        MarkStructureChanged();
        NodeAdded?.Invoke(node);
    }

    internal void OnNodeExited(Node node)
    {
        _nodesById.Remove(node.Id);
        if (_world is not null)
            RemoveEntity(node);
        _process.Remove(node);
        _physics.Remove(node);
        _input.Remove(node);
        _unhandledInput.Remove(node);
        foreach (var group in node.Groups)
            RemoveFromGroup(group.Name, node);
        if (ReferenceEquals(node, CurrentScene))
            CurrentScene = null;
        MarkStructureChanged();
        NodeRemoved?.Invoke(node);
    }

    internal void OnNodeCallbacksChanged(Node node) => UpdateCallbackLists(node);

    private void UpdateCallbackLists(Node node)
    {
        _process.Set(node, node.WantsProcess);
        _physics.Set(node, node.WantsPhysicsProcess);
        _input.Set(node, node.WantsInput);
        _unhandledInput.Set(node, node.WantsUnhandledInput);
    }

    internal void QueueTransformNotification(ITransformNotifiable node) => _transformQueue.Add(node);

    private void FlushTransformNotifications()
    {
        // Index loop: a notification may move other nodes and queue more.
        for (var i = 0; i < _transformQueue.Count; i++)
            _transformQueue[i].FlushTransformNotification();
        _transformQueue.Clear();
    }

    internal void MarkStructureChanged() => _structureVersion++;

    internal void MarkProcessOrderDirty()
    {
        _process.MarkDirty();
        _physics.MarkDirty();
    }

    /// <summary>Assigns <see cref="Node.TreeOrder"/> by an iterative depth-first walk when the tree changed.</summary>
    private void EnsureTreeOrder()
    {
        if (_treeOrderVersion == _structureVersion)
            return;

        long order = 0;
        _orderStack.Clear();
        _orderStack.Push(Root);
        while (_orderStack.Count > 0)
        {
            var node = _orderStack.Pop();
            node.TreeOrder = order++;
            var children = node.ChildList;
            if (children is null)
                continue;
            for (var i = children.Count - 1; i >= 0; i--)
                _orderStack.Push(children[i]);
        }

        _treeOrderVersion = _structureVersion;
    }

    /// <summary>
    /// Frees every node (scene first, then the root) so servers and GPU resources are released. The tree
    /// cannot be used afterwards. Called by <see cref="Engine"/> on close.
    /// </summary>
    public void Shutdown()
    {
        if (_shutDown)
            return;

        ShutdownSceneLoads();
        CloseOverlays();
        CurrentScene = null;
        _pendingScene?.Free();
        _pendingScene = null;
        DropPendingEntityScene();
        while (Root.ChildCount > 0)
            Root.GetChild(Root.ChildCount - 1).Free();
        FlushDeferred();
        ReleaseSceneResources();
        Root.ExitTreeAsRoot();
        Root.Free();
        _timers.Clear();
        _transformQueue.Clear();
        DisposeWorld();
        _shutDown = true;
        Localization.Tr.Untrack(this);
    }

    /// <summary>
    /// The locale changed (<see cref="Localization.Tr"/>): runs <see cref="Node.OnLocaleChanged"/> on every node, parents
    /// first, then <see cref="LocaleChanged"/>. Deferred to the end of the frame while ticking, so nodes never re-translate
    /// in the middle of process callbacks, and to the next <see cref="Tick"/> when the locale changed on another thread
    /// than the one that created the tree.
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
        Root.PropagateLocaleChanged();
        RetranslateOverlays();
        LocaleChanged?.Invoke();
    }

    private sealed class TreeOrderComparer : IComparer<Node>
    {
        public static readonly TreeOrderComparer Instance = new();

        public int Compare(Node? x, Node? y) => x!.TreeOrder.CompareTo(y!.TreeOrder);
    }

    private sealed class PriorityComparer : IComparer<Node>
    {
        public static readonly PriorityComparer Instance = new();

        public int Compare(Node? x, Node? y)
        {
            var byPriority = x!.ProcessPriority.CompareTo(y!.ProcessPriority);
            return byPriority != 0 ? byPriority : x.TreeOrder.CompareTo(y.TreeOrder);
        }
    }

    private enum NodeListKind
    {
        Process,
        Physics,
        Input,
        UnhandledInput,
    }

    /// <summary>
    /// Nodes with one callback enabled: swap-remove membership (each node stores its index), sorted lazily
    /// when membership, priorities or the tree changed, iterated through a reused snapshot so callbacks can
    /// change the tree.
    /// </summary>
    private sealed class NodeList(NodeListKind kind)
    {
        private readonly List<Node> _nodes = [];
        private Node[] _snapshot = [];
        private bool _dirty;
        private int _sortedVersion = -1;

        public void Set(Node node, bool member)
        {
            if (member)
                Add(node);
            else
                Remove(node);
        }

        public void MarkDirty() => _dirty = true;

        /// <summary>Drops the last iteration's references (the next <see cref="Snapshot"/> refills it).</summary>
        // Safe during an iteration: the loops skip the cleared (null) slots for the rest of that frame.
        public void ClearSnapshot() => Array.Clear(_snapshot);

        private void Add(Node node)
        {
            ref var index = ref IndexOf(node);
            if (index >= 0)
                return;
            index = _nodes.Count;
            _nodes.Add(node);
            _dirty = true;
        }

        public void Remove(Node node)
        {
            ref var index = ref IndexOf(node);
            if (index < 0)
                return;

            var last = _nodes.Count - 1;
            if (index != last)
            {
                var moved = _nodes[last];
                _nodes[index] = moved;
                IndexOf(moved) = index;
            }

            _nodes.RemoveAt(last);
            index = -1;
            _dirty = true;
        }

        public ReadOnlySpan<Node> Snapshot(SceneTree tree)
        {
            if (_dirty || _sortedVersion != tree._structureVersion)
            {
                tree.EnsureTreeOrder();
                _nodes.Sort(kind is NodeListKind.Process or NodeListKind.Physics
                    ? PriorityComparer.Instance
                    : TreeOrderComparer.Instance);
                for (var i = 0; i < _nodes.Count; i++)
                    IndexOf(_nodes[i]) = i;
                _dirty = false;
                _sortedVersion = tree._structureVersion;
            }

            var count = _nodes.Count;
            if (_snapshot.Length < count)
                _snapshot = new Node[Math.Max(count, _snapshot.Length * 2)];
            _nodes.CopyTo(_snapshot);
            // Stale references past `count` are harmless (never read) but keep freed nodes alive; clear them.
            if (_snapshot.Length > count && _snapshot[count] is not null)
                Array.Clear(_snapshot, count, _snapshot.Length - count);
            return new ReadOnlySpan<Node>(_snapshot, 0, count);
        }

        private ref int IndexOf(Node node)
        {
            if (kind == NodeListKind.Process)
                return ref node.ProcessListIndex;
            if (kind == NodeListKind.Physics)
                return ref node.PhysicsListIndex;
            if (kind == NodeListKind.Input)
                return ref node.InputListIndex;
            return ref node.UnhandledInputListIndex;
        }
    }
}

/// <summary>A one-shot timer from <see cref="SceneTree.CreateTimer"/>.</summary>
public sealed class SceneTreeTimer
{
    internal SceneTreeTimer(float seconds, bool processAlways, bool processInPhysics)
    {
        TimeLeft = seconds;
        ProcessAlways = processAlways;
        ProcessInPhysics = processInPhysics;
    }

    /// <summary>Seconds until <see cref="Timeout"/>.</summary>
    public float TimeLeft { get; set; }

    public bool ProcessAlways { get; }
    public bool ProcessInPhysics { get; }

    public event Action? Timeout;

    internal void RaiseTimeout() => Timeout?.Invoke();
}

/// <summary>Implemented by 2D/3D nodes: the tree batches their transform-changed notifications (server sync).</summary>
internal interface ITransformNotifiable
{
    void OnEnteredTree();
    void FlushTransformNotification();
}
