using System.Diagnostics;

namespace MainframeEngine;

/// <summary>The stages of a <see cref="SceneLoad"/>, in order (the last three are final).</summary>
public enum SceneLoadStage
{
    /// <summary>Worker: reading the scene file (<see cref="ResourceLoader"/>, with its external resources).</summary>
    Loading,

    /// <summary>Worker: building the meshes of its terrain, trees and forests.</summary>
    Preparing,

    /// <summary>Worker: the images of the textures created so far finish decoding (<see cref="ImagePrefetch"/>).</summary>
    Decoding,

    /// <summary>Main thread: the scene replaces the current one (its entities are spawned).</summary>
    Entering,

    /// <summary>
    /// Main thread: the scene runs and renders behind the loading screen — its first frames create the GPU resources and
    /// pipelines — until <see cref="SceneLoadOptions.WarmUpFrames"/> have passed.
    /// </summary>
    WarmingUp,

    /// <summary>The scene is current and loaded.</summary>
    Done,

    /// <summary>The load threw (<see cref="SceneLoad.Error"/>); the current scene was left as it was.</summary>
    Failed,

    /// <summary>Cancelled (<see cref="SceneLoad.Cancel"/>, another scene change, or the tree shut down) before it completed.</summary>
    Canceled,
}

/// <summary>Options of <see cref="SceneTree.ChangeSceneToFileAsync"/>.</summary>
public sealed record SceneLoadOptions
{
    /// <summary>Frames the new scene renders behind the loading screen before the load completes (default 2: its first frames create its GPU resources and pipelines).</summary>
    public int WarmUpFrames { get; init; } = 2;

    /// <summary>Decode the images of textures created during the load on worker threads (<see cref="ImagePrefetch"/>; default on).</summary>
    public bool PrefetchImages { get; init; } = true;

    /// <summary>
    /// Keep the load at least this long (seconds) before the scene enters the tree (QA of a loading screen, <c>--loading-hold</c>);
    /// default 0.
    /// </summary>
    public float HoldSeconds { get; init; }

    /// <summary>
    /// Spread the warm-up over more frames so none stalls the main loop (ADR 0238; default off):
    /// textures that process-wide caches created before the load decode on the pool when their upload first needs them
    /// (<see cref="ImagePrefetch.AcceptLateTextures"/>), and the renderer creates the GPU resources of new meshes within a
    /// per-frame budget (<see cref="SceneLoadPacing"/>); the warm-up waits for both. Off, the warm-up keeps its frame count,
    /// which games' captures and physics timelines rely on.
    /// </summary>
    public bool PaceWarmUp { get; init; }
}

/// <summary>
/// An asynchronous scene change (<see cref="SceneTree.ChangeSceneToFileAsync"/>, ADR 0183), Godot's
/// <c>load_threaded_request</c> + <c>change_scene_to_packed</c> in one: a worker thread reads the scene, builds the meshes of
/// its terrain, trees and forests, and decodes the images of the textures it created; then, on the main thread, the scene replaces
/// the current one and runs a few frames behind the loading screen. Meanwhile the main loop keeps running:
/// window events, audio and the loading screen (<see cref="LoadingScreen"/>) never stall on the load.
/// </summary>
/// <remarks>
/// The tree advances the load at the start of every <see cref="SceneTree.Tick"/>. <see cref="Progress"/> combines the
/// stages with fixed weights and never goes back.
/// Nothing here allocates per frame once the load is done; while it runs it may.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The cancellation source has no timer; nothing to dispose.")]
public sealed class SceneLoad
{
    // Stage weights of the progress bar (sum 1): terrain and trees dominate heavy scenes.
    private const float LoadingWeight = 0.1f, PreparingWeight = 0.55f, DecodingWeight = 0.12f,
        EnteringWeight = 0.05f, WarmingUpWeight = 0.18f, BuildingWeight = 0.35f;

    private const int PreparingSteps = 3;

    private readonly SceneTree _tree;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Stopwatch _watch = new();
    private Task? _worker;
    private volatile int _stage;
    private volatile int _prepared; // of the PreparingSteps
    private EntityScene? _scene; // from the worker, until it enters
    private bool _entered;
    private volatile ImagePrefetch? _prefetch;
    private int _warmFrames;
    private float _progress;
    private string _stageText = "Loading";
    private string? _stageDetail;
    private bool _completedRaised;
    private bool _pacing;
    private readonly Func<SceneBuildProgress, EntityScene>? _build; // for a part that code makes, instead of a file
    private readonly SceneBuildProgress? _building;

    internal SceneLoad(SceneTree tree, string pathOrUid, SceneLoadOptions options, Func<SceneBuildProgress, EntityScene>? build = null)
    {
        _tree = tree;
        Path = pathOrUid;
        Options = options;
        _build = build;
        _building = build is null ? null : new SceneBuildProgress(_cancel.Token);
    }

    /// <summary>The scene's path or UID; the name that was given to a part of a scene (<see cref="SceneTree.AddToSceneAsync"/>).</summary>
    public string Path { get; }

    public SceneLoadOptions Options { get; }

    public SceneLoadStage Stage => (SceneLoadStage)_stage;

    /// <summary>True once the load is done, failed or was cancelled.</summary>
    public bool IsCompleted => Stage >= SceneLoadStage.Done;

    /// <summary>True when the scene is current and loaded.</summary>
    public bool IsDone => Stage == SceneLoadStage.Done;

    /// <summary>Why the load failed (null otherwise).</summary>
    public Exception? Error { get; private set; }

    /// <summary>Overall progress, 0–1, monotonic (updated by the main thread each frame).</summary>
    public float Progress => Stage == SceneLoadStage.Done ? 1f : _progress;

    /// <summary>
    /// What the load is doing, for the loading screen ("Loading", "Decoding textures", "Preparing shaders"). Updated by the main
    /// thread each frame.
    /// </summary>
    public string StageText => _stageText;

    /// <summary>
    /// A detail line for the stage, or null: the textures decoded so far ("112 / 274 textures"), the warm-up frame. Updated by the main thread each frame.
    /// </summary>
    public string? StageDetail => _stageDetail;

    /// <summary>Time since the load started.</summary>
    public TimeSpan Elapsed => _watch.Elapsed;

    /// <summary>The entities of a part that was added to the scene (<see cref="SceneTree.AddToSceneAsync"/>), from <see cref="SceneLoadStage.WarmingUp"/> on; else null.</summary>
    public SceneEntities? Added { get; private set; }

    /// <summary>Called on the main thread once the scene is current, before anything of it runs. What it throws is not a failure of the load.</summary>
    internal Action? Entered { get; set; }

    /// <summary>Raised on the main thread when the load completes (done, failed or cancelled).</summary>
    public event Action<SceneLoad>? Completed;

    /// <summary>
    /// Cancels the load: the worker stops at its next check, what it loaded is released and the current scene stays. A load that already entered the tree only stops waiting
    /// (the scene stays current). No effect once completed.
    /// </summary>
    public void Cancel()
    {
        if (IsCompleted)
            return;
        _cancel.Cancel();
        if (Stage >= SceneLoadStage.Entering)
            Complete(SceneLoadStage.Canceled, null);
    }

    internal void Start()
    {
        _watch.Start();
        _prefetch = Options.PrefetchImages ? ImagePrefetch.Begin() : null;
        _worker = Task.Run(RunWorker, _cancel.Token);
    }

    // ── Worker ───────────────────────────────────────────────────────────────────────────────────────────────

    private void RunWorker()
    {
        // G10: the worker is the profiler's "Loader" lane while it runs (a pool thread: unnamed again afterwards).
        Profiler.SetThreadName("Loader");
        try
        {
            using var loadScope = EngineMarkers.LoadScene.Auto();
            RunWorkerStages();
        }
        finally
        {
            Profiler.SetThreadName(null);
        }
    }

    private void RunWorkerStages()
    {
        var token = _cancel.Token;
        _prefetch?.CollectOnCurrentFlow(); // the textures this flow (and the tasks it starts) creates decode ahead
        SetStage(SceneLoadStage.Loading);
        var scene = _scene = _build?.Invoke(_building!) ?? ResourceLoader.Load<EntityScene>(Path); // reading it makes the prefab, meshes and materials
        token.ThrowIfCancellationRequested();

        SetStage(SceneLoadStage.Preparing);
        WalkableEntities3D.Prepare(scene.Prefab, token);
        Ecs.Terrains.Prepare(scene.Prefab, token);
        _prepared = 1;
        Ecs.TreeInstances.Prepare(scene.Prefab, token);
        _prepared = 2;
        Ecs.Forests.Prepare(scene.Prefab, token);
        Decode(token);
    }

    private void Decode(CancellationToken token)
    {
        SetStage(SceneLoadStage.Decoding);
        _prefetch?.WhenAll().Wait(token);
        token.ThrowIfCancellationRequested();
    }

    private void SetStage(SceneLoadStage stage) => _stage = (int)stage;

    // ── Main thread ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Advances the load; the tree calls it at the start of every tick (main thread).</summary>
    internal void Advance()
    {
        if (IsCompleted)
        {
            ReleaseCancelled();
            return;
        }

        try
        {
            AdvanceCore();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"[Scene] Loading '{Path}' failed: {e.Message}");
            Complete(SceneLoadStage.Failed, e);
        }

        UpdateProgress();
        if (!_entered)
            return;
        _entered = false;
        Entered?.Invoke();
    }

    private void AdvanceCore()
    {
        if (Stage < SceneLoadStage.Entering)
        {
            if (_worker is not { IsCompleted: true } worker)
                return;
            if (worker.IsCanceled || _cancel.IsCancellationRequested || worker.Exception?.InnerException is OperationCanceledException)
            {
                Complete(SceneLoadStage.Canceled, null);
                return;
            }

            if (worker.Exception is { } failure)
            {
                var error = failure.InnerException ?? failure;
                Log.Error($"[Scene] Loading '{Path}' failed: {error.Message}");
                Complete(SceneLoadStage.Failed, error);
                return;
            }

            if (_watch.Elapsed.TotalSeconds < Options.HoldSeconds)
                return;
            Enter();
            return;
        }

        // Warming up: count the frames rendered since the scene entered.
        _warmFrames++;
        var paced = !_pacing || (_prefetch is not { HasPendingWork: true } && SceneLoadPacing.DeferredLastFrame == 0);
        paced &= _tree.WorldOrNull?.Streaming.IsComplete ?? true; // the cells of a streamed world
        if (_warmFrames >= Options.WarmUpFrames && paced)
            Complete(SceneLoadStage.Done, null);
    }

    private void Enter()
    {
        SetStage(SceneLoadStage.Entering);
        var scene = _scene!;
        _scene = null;
        if (_build is null)
            _tree.EnterLoadedScene(scene);
        else
            Added = _tree.EnterPart(scene);

        // PaceWarmUp: textures the scene's first frames use that no load prepared (process-wide caches made them earlier)
        // decode on the pool too, and new GPU resources spread over frames; the warm-up waits for both.
        if (Options.PaceWarmUp)
        {
            _prefetch?.AcceptLateTextures();
            SceneLoadPacing.Begin(); // the renderer spreads the new GPU resources over the warm-up frames
            _pacing = true;
        }

        SetStage(SceneLoadStage.WarmingUp);
        _entered = true;
        Log.Info($"[Scene] '{Path}' entered the tree after {_watch.Elapsed.TotalSeconds:0.00} s; warming up.");
    }

    private void Complete(SceneLoadStage stage, Exception? error)
    {
        if (IsCompleted)
            return;
        Error = error;
        SetStage(stage);
        _watch.Stop();
        if (_pacing)
        {
            _pacing = false;
            SceneLoadPacing.End();
        }

        _prefetch?.Dispose(); // decoded images not used by now decode on demand again
        _prefetch = null;
        if (stage == SceneLoadStage.Done)
        {
            _progress = 1f;
            Log.Info($"[Scene] '{Path}' loaded in {_watch.Elapsed.TotalSeconds:0.00} s.");
        }

        ReleaseCancelled();
        if (_completedRaised)
            return;
        _completedRaised = true;
        Completed?.Invoke(this);
    }

    // A failed or cancelled load releases what its worker loaded, once the worker has stopped.
    private void ReleaseCancelled()
    {
        if (Stage == SceneLoadStage.Done || _worker is { IsCompleted: false })
            return;
        if (_scene is { ReferenceCount: > 0 } scene)
            scene.Release();
        _scene = null;
    }

    /// <summary>True when the worker has stopped (or never started): nothing is left to release.</summary>
    internal bool IsWorkerIdle => _worker is null or { IsCompleted: true };

    /// <summary>Waits up to <paramref name="timeout"/> for the worker to stop (tree shutdown).</summary>
    internal void WaitForWorker(TimeSpan timeout)
    {
        try
        {
            _worker?.Wait(timeout);
        }
        catch (AggregateException)
        {
            // reported by Advance; at shutdown nobody listens
        }

        ReleaseCancelled();
    }

    private void UpdateProgress()
    {
        var stage = Stage;
        float value;
        string text;
        string? detail = null;
        switch (stage)
        {
            case SceneLoadStage.Loading:
                value = _building is { } part ? BuildingWeight * part.Fraction : 0f;
                text = _building?.Text ?? "Loading";
                break;
            case SceneLoadStage.Preparing:
                // What code builds takes most of the time that a file has for its meshes.
                var before = _building is null ? LoadingWeight : BuildingWeight;
                value = before + (LoadingWeight + PreparingWeight - before) * _prepared / PreparingSteps;
                text = "Preparing the world";
                break;
            case SceneLoadStage.Decoding:
                value = LoadingWeight + PreparingWeight + DecodingWeight * (_prefetch?.Fraction ?? 1f);
                text = _prefetch is { Count: > 0 } prefetch ? $"Decoding textures ({prefetch.Completed}/{prefetch.Count})" : "Decoding textures";
                detail = _prefetch is { Count: > 0 } decoding ? $"{decoding.Completed} / {decoding.Count} textures" : null;
                break;
            case SceneLoadStage.Entering:
                value = 1f - EnteringWeight - WarmingUpWeight;
                text = "Entering the world";
                break;
            case SceneLoadStage.WarmingUp:
                {
                    var frames = Options.WarmUpFrames <= 0 ? 1f : Math.Min(1f, _warmFrames / (float)Options.WarmUpFrames);
                    value = 1f - WarmingUpWeight + WarmingUpWeight * frames;
                    text = "Preparing shaders";
                    detail = _pacing && _prefetch is { HasPendingWork: true } late ? $"{late.Completed} / {late.Count} textures"
                        : _pacing && SceneLoadPacing.DeferredLastFrame > 0 ? $"{SceneLoadPacing.DeferredLastFrame} objects to upload"
                        : $"Frame {_warmFrames}";
                    break;
                }
            case SceneLoadStage.Done:
                value = 1f;
                text = "Ready";
                break;
            default:
                value = _progress;
                text = stage == SceneLoadStage.Failed ? "Failed" : "Cancelled";
                break;
        }

        _progress = Math.Max(_progress, Math.Clamp(value, 0f, 1f));
        _stageText = text;
        _stageDetail = detail;
    }
}
