using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>Asynchronous scene changes (ADR 0183): the loader's state machine, progress, errors, cancellation, pacing.</summary>
[Collection(nameof(SerialResources))]
public sealed class SceneLoadTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-scene-load", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private readonly SceneTree _tree = new();

    public SceneLoadTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        _tree.Shutdown();
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        try
        {
            Directory.Delete(_project, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    private string SaveLevel(string name)
    {
        using var world = new World();
        world.Spawn(new LocalTransform(Vector3.Zero));
        var uid = EntityScene.FromWorld(world).Save(ContentPath($"{name}.mfscene"));
        ResourceLoader.ClearCache();
        return uid;
    }

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    // Ticks the tree like a game loop until the load completes, recording what the loading screen would show.
    private List<(SceneLoadStage Stage, float Progress)> RunToCompletion(SceneLoad load)
    {
        var seen = new List<(SceneLoadStage, float)>();
        var watch = Stopwatch.StartNew();
        while (!load.IsCompleted)
        {
            Assert.True(watch.Elapsed < Timeout, $"The load is stuck in {load.Stage}.");
            Tick();
            seen.Add((load.Stage, load.Progress));
            Thread.Sleep(1);
        }

        return seen;
    }

    [Fact]
    public void TheSceneLoadsInTheBackgroundEntersAndWarmsUp()
    {
        var uid = SaveLevel("Level");
        var completed = 0;
        var load = _tree.ChangeSceneToFileAsync(uid);
        load.Completed += _ => completed++;
        Assert.Same(load, _tree.CurrentLoad);
        Assert.True(_tree.IsLoading);

        var seen = RunToCompletion(load);

        Assert.Equal(SceneLoadStage.Done, load.Stage);
        Assert.True(load.IsDone);
        Assert.Null(load.Error);
        Assert.Equal(1, completed);
        Assert.Null(_tree.CurrentLoad);
        Assert.False(_tree.IsLoading);
        Assert.Equal("Assets/Level.mfscene", _tree.CurrentScenePath);

        // Stages only move forward; progress never goes back and ends at 1.
        for (var i = 1; i < seen.Count; i++)
        {
            Assert.True(seen[i].Stage >= seen[i - 1].Stage, $"Stage went back: {seen[i - 1].Stage} → {seen[i].Stage}.");
            Assert.True(seen[i].Progress >= seen[i - 1].Progress, $"Progress went back: {seen[i - 1].Progress} → {seen[i].Progress}.");
        }

        Assert.Contains(seen, s => s.Stage == SceneLoadStage.WarmingUp);
        Assert.Equal(1f, load.Progress);
        Assert.Equal("Ready", load.StageText);

        // The tree holds the loader reference, as ChangeSceneToFile does.
        Assert.True(ResourceLoader.IsCached(uid));
        _tree.UnloadCurrentScene();
        Assert.False(ResourceLoader.IsCached(uid));
    }

    // A scene of code, with one entity.
    private static EntityScene Built()
    {
        using var world = new World();
        return EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["here"] = world.Spawn(LocalTransform.Identity) });
    }

    [Fact]
    public void AMissingSceneFails()
    {
        var load = _tree.ChangeSceneToFileAsync("Assets/Nowhere.mfscene");
        RunToCompletion(load);
        Assert.Equal(SceneLoadStage.Failed, load.Stage);
        Assert.IsType<FileNotFoundException>(load.Error);
        Assert.Null(_tree.CurrentScenePath);
    }

    [Fact]
    public void CancellingStopsTheLoadAndReleasesWhatItRead()
    {
        var uid = SaveLevel("Cancelled");
        _tree.ChangeScene(Built());
        var load = _tree.ChangeSceneToFileAsync(uid, new SceneLoadOptions { HoldSeconds = 1000f }); // read, and waiting to enter
        var watch = Stopwatch.StartNew();
        while (load.Stage != SceneLoadStage.Decoding || !load.IsWorkerIdle)
        {
            Assert.True(watch.Elapsed < Timeout);
            Tick();
            Thread.Sleep(1);
        }

        Assert.True(ResourceLoader.IsCached(uid));
        load.Cancel();
        RunToCompletion(load);

        Assert.Equal(SceneLoadStage.Canceled, load.Stage);
        Assert.Null(load.Error);
        Assert.False(_tree.World.Resource<SceneEntities>().Find("here").IsNull);
        Assert.False(_tree.IsLoading);
        Assert.False(ResourceLoader.IsCached(uid));
    }

    [Fact]
    public void ANewerSceneChangeCancelsALoadInProgress()
    {
        var uid = SaveLevel("Overtaken");
        var load = _tree.ChangeSceneToFileAsync(uid);

        _tree.ChangeScene(Built());
        Assert.Null(_tree.CurrentLoad);

        var watch = Stopwatch.StartNew();
        while (!load.IsCompleted)
        {
            Assert.True(watch.Elapsed < Timeout);
            Tick();
            Thread.Sleep(1);
        }

        Assert.Equal(SceneLoadStage.Canceled, load.Stage);
        Assert.False(_tree.World.Resource<SceneEntities>().Find("here").IsNull);

        // A second async change replaces the first the same way.
        var first = _tree.ChangeSceneToFileAsync(uid);
        var second = _tree.ChangeSceneToFileAsync(uid);
        RunToCompletion(second);
        Assert.True(first.IsCompleted);
        Assert.Equal(SceneLoadStage.Canceled, first.Stage);
        Assert.Equal(SceneLoadStage.Done, second.Stage);
        Assert.Equal("Assets/Overtaken.mfscene", _tree.CurrentScenePath);
    }

    [Fact]
    public void HoldKeepsTheLoadBeforeEntering()
    {
        var uid = SaveLevel("Held");
        var load = _tree.ChangeSceneToFileAsync(uid, new SceneLoadOptions { HoldSeconds = 0.3f, WarmUpFrames = 0 });
        RunToCompletion(load);
        Assert.Equal(SceneLoadStage.Done, load.Stage);
        Assert.True(load.Elapsed >= TimeSpan.FromSeconds(0.3));
    }

    [Fact]
    public void LoadThreadedLoadsOnAWorkerAndSharesTheCache()
    {
        var uid = ResourceSaver.Save(new TestResource { Value = 9 }, ContentPath("Data.mfres"));
        ResourceLoader.ClearCache();

        using var task = ResourceLoader.LoadThreaded<TestResource>(uid);
        var watch = Stopwatch.StartNew();
        while (task.Status == ResourceLoadStatus.InProgress)
        {
            Assert.True(watch.Elapsed < Timeout);
            Thread.Sleep(1);
        }

        Assert.Equal(ResourceLoadStatus.Loaded, task.Status);
        Assert.Equal(1f, task.Progress);
        var loaded = task.Result;
        Assert.Equal(9, loaded.Value);
        var again = ResourceLoader.Load<TestResource>(uid);
        Assert.Same(loaded, again);
        again.Release();
        loaded.Release();
        Assert.False(ResourceLoader.IsCached(uid));

        using var missing = ResourceLoader.LoadThreaded<TestResource>("Assets/Missing.mfres");
        Assert.Throws<FileNotFoundException>(() => missing.Result);
        Assert.Equal(ResourceLoadStatus.Failed, missing.Status);
        Assert.IsType<FileNotFoundException>(missing.Error);
    }

    [Fact]
    public async Task ADisposedLoadTaskReleasesAResultNobodyTook()
    {
        var uid = ResourceSaver.Save(new TestResource { Value = 3 }, ContentPath("Unused.mfres"));
        ResourceLoader.ClearCache();
        var task = ResourceLoader.LoadThreaded<TestResource>(uid);
        await task.AsTask().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(ResourceLoader.IsCached(uid));
        task.Dispose();
        Assert.False(ResourceLoader.IsCached(uid));
    }

    [Fact]
    public void TheWarmUpPacesTheRendererAndWaitsForItsDeferredCreations()
    {
        var uid = SaveLevel("Paced");
        var load = _tree.ChangeSceneToFileAsync(uid, new SceneLoadOptions { PaceWarmUp = true });
        var watch = Stopwatch.StartNew();
        while (load.Stage != SceneLoadStage.WarmingUp)
        {
            Assert.True(watch.Elapsed < Timeout);
            Tick();
            Thread.Sleep(1);
        }

        Assert.True(SceneLoadPacing.IsActive);
        SceneLoadPacing.ReportDeferred(12); // the renderer left nodes for later frames
        Tick(5);
        Assert.Equal(SceneLoadStage.WarmingUp, load.Stage);
        Assert.Equal("12 objects to upload", load.StageDetail);
        SceneLoadPacing.ReportDeferred(0);
        Tick(2);
        Assert.Equal(SceneLoadStage.Done, load.Stage);
        Assert.False(SceneLoadPacing.IsActive);

        // Without PaceWarmUp (games by default) the warm-up keeps its frame count and never waits for the renderer.
        var plain = _tree.ChangeSceneToFileAsync(SaveLevel("Plain"));
        while (plain.Stage != SceneLoadStage.WarmingUp && !plain.IsCompleted)
        {
            Assert.True(watch.Elapsed < Timeout);
            Tick();
            Thread.Sleep(1);
        }

        Assert.False(SceneLoadPacing.IsActive);
        SceneLoadPacing.ReportDeferred(12);
        RunToCompletion(plain);
        Assert.Equal(SceneLoadStage.Done, plain.Stage);
        SceneLoadPacing.ReportDeferred(0);
    }

    private static EntityScene BuildPart(SceneBuildProgress progress)
    {
        using var world = new World();
        progress.Report(0.5f, "Raising hills");
        var hill = world.Spawn(new LocalTransform(Vector3.One));
        var tree = world.Spawn(new LocalTransform(Vector3.UnitY), new Parent(hill));
        return EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["hill"] = hill, ["tree"] = tree });
    }

    [Fact]
    public void APartMadeByCodeJoinsTheSceneAndLeavesWithIt()
    {
        _tree.ChangeSceneToFile(SaveLevel("Level"));
        var worker = 0;
        var load = _tree.AddToSceneAsync("hills", progress =>
        {
            worker = Environment.CurrentManagedThreadId;
            return BuildPart(progress);
        });
        Assert.True(_tree.IsLoading);
        Assert.Null(load.Added);

        var seen = RunToCompletion(load);

        Assert.True(load.IsDone, load.Error?.ToString());
        Assert.False(_tree.IsLoading);
        Assert.NotEqual(Environment.CurrentManagedThreadId, worker);
        for (var i = 1; i < seen.Count; i++)
            Assert.True(seen[i].Progress >= seen[i - 1].Progress);
        Assert.Equal("Assets/Level.mfscene", _tree.CurrentScenePath);
        var hill = load.Added!["hill"];
        Assert.Equal(hill, _tree.World.Read<Parent>(load.Added["tree"]).Value);

        _tree.UnloadCurrentScene();
        Tick();
        Assert.False(_tree.World.IsAlive(hill));
        Assert.False(_tree.World.IsAlive(load.Added["tree"]));
    }

    [Fact]
    public void APartThatFailsLeavesTheSceneAsItWas()
    {
        _tree.ChangeSceneToFile(SaveLevel("Level"));
        var load = _tree.AddToSceneAsync("hills", static _ => throw new InvalidOperationException("no hills"));
        RunToCompletion(load);

        Assert.Equal(SceneLoadStage.Failed, load.Stage);
        Assert.Equal("no hills", load.Error!.Message);
        Assert.Equal("Assets/Level.mfscene", _tree.CurrentScenePath);
        Assert.False(_tree.IsLoading);
    }

    [Fact]
    public void AnotherSceneCancelsAPartThatIsStillMade()
    {
        _tree.ChangeSceneToFile(SaveLevel("Level"));
        using var started = new ManualResetEventSlim();
        var load = _tree.AddToSceneAsync("hills", progress =>
        {
            started.Set();
            while (true)
            {
                progress.Report(0.1f);
                Thread.Sleep(1);
            }
        });
        Assert.True(started.Wait(Timeout, TestContext.Current.CancellationToken));
        _tree.ChangeSceneToFile(SaveLevel("Next"));
        RunToCompletion(load);

        Assert.Equal(SceneLoadStage.Canceled, load.Stage);
        Assert.Null(load.Added);
        Assert.False(_tree.IsLoading);
    }
}
