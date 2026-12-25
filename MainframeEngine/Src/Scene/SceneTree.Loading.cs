using MainframeEngine.Ecs;

namespace MainframeEngine;

// ADR 0183: asynchronous scene changes and the loading state the hosts and the loading screen read.
public sealed partial class SceneTree
{
    private SceneLoad? _sceneLoad;
    private readonly List<SceneLoad> _retiredLoads = [];
    private readonly List<SceneLoad> _parts = [];
    private int _loadingScreens;

    /// <summary>
    /// Loads a scene by path or UID on a worker thread and makes it current when it is ready (Godot's
    /// <c>ResourceLoader.load_threaded_request</c> then <c>change_scene_to_packed</c>): see <see cref="SceneLoad"/>.
    /// The current scene keeps running until the new one enters the tree. Show progress with a <see cref="LoadingScreen"/>
    /// (<see cref="GameHost"/> does for the start scene). A newer scene change — this or the synchronous ones — cancels a
    /// load still in progress. The tree holds the loader reference, as <see cref="ChangeSceneToFile"/> does.
    /// </summary>
    public SceneLoad ChangeSceneToFileAsync(string pathOrUid, SceneLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pathOrUid);
        ObjectDisposedException.ThrowIf(_shutDown, this);
        CancelSceneLoad();
        var load = new SceneLoad(this, pathOrUid, options ?? new SceneLoadOptions());
        _sceneLoad = load;
        load.Start();
        return load;
    }

    /// <summary>
    /// Adds a part to the current scene that code makes, such as a generated valley, without stopping the game (docs/assets/scene-serialization.md#a-part-made-by-code).
    /// <paramref name="build"/> runs on a worker, in a <see cref="Ecs.World"/> of its own, and gives what it made as an <see cref="EntityScene"/> (<see cref="EntityScene.FromWorld"/>). The meshes
    /// of its terrain, trees and forests and the images of its textures are prepared there too. Then its entities are spawned at the start of a frame, and they leave with the scene. To hold the game until
    /// then, show a <see cref="LoadingScreen"/> with the load that this returns.
    /// </summary>
    /// <param name="name">What the log calls it.</param>
    /// <param name="build">Makes the part. An <see cref="EntityScene.Environment"/> of it replaces the one of the scene.</param>
    /// <param name="options">How it is loaded.</param>
    public SceneLoad AddToSceneAsync(string name, Func<SceneBuildProgress, EntityScene> build, SceneLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(build);
        ObjectDisposedException.ThrowIf(_shutDown, this);
        var load = new SceneLoad(this, name, options ?? new SceneLoadOptions(), build);
        _parts.Add(load);
        load.Start();
        return load;
    }

    /// <summary>The asynchronous scene change in progress (<see cref="ChangeSceneToFileAsync"/>), or null.</summary>
    public SceneLoad? CurrentLoad => _sceneLoad;

    /// <summary>
    /// True while a scene is loading (<see cref="CurrentLoad"/>) or a <see cref="LoadingScreen"/> is still shown (fading
    /// out). Hosts count frames (<c>--max-frames</c>, <c>--screenshot</c>) only when it is false, so captures and timings
    /// start once the game is on screen.
    /// </summary>
    public bool IsLoading => _sceneLoad is not null || _loadingScreens > 0 || _parts.Count > 0;

    internal void AddLoadingScreen() => _loadingScreens++;

    internal void RemoveLoadingScreen() => _loadingScreens = Math.Max(0, _loadingScreens - 1);

    // A synchronous scene change (or an unload) outranks a load still in progress.
    private void CancelSceneLoad()
    {
        foreach (var part in _parts)
            Retire(part); // of the scene that goes
        _parts.Clear();
        if (_sceneLoad is not { } load)
            return;
        _sceneLoad = null;
        Retire(load);
    }

    private void Retire(SceneLoad load)
    {
        load.Cancel();
        if (!load.IsCompleted || !load.IsWorkerIdle)
            _retiredLoads.Add(load); // advanced until it completes and its worker stops, then it frees what it built
    }

    /// <summary>Spawns a part of the scene; whatever of it is attached to nothing leaves with the scene.</summary>
    internal SceneEntities EnterPart(EntityScene part)
    {
        var added = part.Spawn(World);
        foreach (var entity in added.All)
        {
            if (!World.Has<Parent>(entity))
                World.Add<WithScene>(entity);
        }

        Release(part);
        return added;
    }

    /// <summary>Called by a <see cref="SceneLoad"/> when its scene is ready: it replaces the current scene now (main thread, outside a tick). The tree has its loader reference from here on.</summary>
    internal void EnterLoadedScene(EntityScene scene) => ChangeSceneNow(scene);

    /// <summary>The document and the title of loading screens that systems ask for (<see cref="NextScene.WithLoadingScreen"/>): the project's, set by its host.</summary>
    internal (string? Source, string? Title) LoadingScreenLook { get; set; }

    // At the start of every tick, before anything processes: the scene enters as ChangeSceneToFile would have entered it
    // from the game loop, so its first tick is a whole one.
    private void AdvanceSceneLoads()
    {
        if (_sceneLoad is { } load)
        {
            load.Advance();
            if (load.IsCompleted && ReferenceEquals(_sceneLoad, load))
                _sceneLoad = null;
        }

        for (var i = 0; i < _parts.Count; i++)
        {
            var part = _parts[i];
            part.Advance();
            if (part.IsCompleted && i < _parts.Count && ReferenceEquals(_parts[i], part)) // what waited for it may have changed the scene
                _parts.RemoveAt(i--);
        }

        for (var i = _retiredLoads.Count - 1; i >= 0; i--)
        {
            var retired = _retiredLoads[i];
            retired.Advance();
            if (retired is not { IsCompleted: true, IsWorkerIdle: true })
                continue;
            retired.Advance(); // releases what the worker loaded
            _retiredLoads.RemoveAt(i);
        }
    }

    private void ShutdownSceneLoads()
    {
        CancelSceneLoad();
        foreach (var retired in _retiredLoads)
            retired.WaitForWorker(TimeSpan.FromSeconds(5));
        _retiredLoads.Clear();
    }
}
