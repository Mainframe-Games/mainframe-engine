using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.UI;

/// <summary>The loading screen (ADR 0183) headless: the engine's document binds the load's state, glides, fades and frees itself.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class LoadingScreenTests
{
    [Fact]
    public void TheDefaultScreenShowsTheTitleStageAndProgress()
    {
        using var ui = new UiTestTree();
        var screen = new LoadingScreen { Title = "Test Game", Stage = "Growing trees", Progress = 0.4f };
        screen.ShowIn(ui.Tree);
        Assert.True(ui.Tree.IsLoading);
        Assert.Equal(LoadingScreen.DefaultSource, screen.View.Source);
        Assert.Equal(LoadingScreen.DefaultLayer, screen.Screen.Layer);

        ui.Tick(120); // the bar glides to the target
        var document = screen.View;
        Assert.True(document.IsLoaded);
        Assert.True(document.Modal); // the game below gets no input while loading
        Assert.Contains("Test Game", document.GetElementById("title")!.InnerRml, StringComparison.Ordinal);
        Assert.Contains("Growing trees", document.GetElementById("stage")!.InnerRml, StringComparison.Ordinal);
        Assert.Equal(0.4f, screen.ShownProgress, 3);
        Assert.Contains("40%", document.GetElementById("percent")!.InnerRml, StringComparison.Ordinal);

        // Progress only goes forward; the stage follows.
        screen.Progress = 0.2f;
        screen.Stage = "Compiling shaders";
        ui.Tick(10);
        Assert.Equal(0.4f, screen.ShownProgress, 3);
        Assert.Contains("Compiling shaders", document.GetElementById("stage")!.InnerRml, StringComparison.Ordinal);
    }

    [Fact]
    public void FadingOutFreesTheScreenAndEndsTheLoadingState()
    {
        using var ui = new UiTestTree();
        var screen = new LoadingScreen { Title = "Fade", FadeSeconds = 0.25f, Progress = 1f };
        screen.ShowIn(ui.Tree);
        ui.Tick(2);
        Assert.True(ui.Tree.IsLoading);

        screen.FadeOut();
        Assert.True(screen.IsFading);
        Assert.False(screen.View.Modal); // the game gets input while the screen fades
        ui.Tick(5);
        Assert.True(screen.IsOpen);
        Assert.True(ui.Tree.IsLoading);
        ui.Tick(20); // 0.25 s at 60 fps
        Assert.False(screen.IsOpen);
        Assert.False(ui.Tree.IsLoading);
    }

    [Fact]
    public void AScreenFollowingALoadFadesWhenTheLoadCompletes()
    {
        // An absolute path: this collection runs beside the ones that swap AssetDatabase.Current.
        var folder = Directory.CreateTempSubdirectory("mf-loading-screen").FullName;
        try
        {
            var path = Path.Combine(folder, "Level.mfscene");
            WriteLevel(path);
            using var ui = new UiTestTree();
            var load = ui.Tree.ChangeSceneToFileAsync(path);
            var screen = LoadingScreen.Show(ui.Tree, load, title: "Loaded");
            Assert.Same(load, screen.Load);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (screen.IsOpen)
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Stuck: load {load.Stage}, fading {screen.IsFading}.");
                ui.Tick();
                Thread.Sleep(1);
            }

            Assert.True(load.IsDone);
            Assert.False(ui.Tree.World.Resource<SceneEntities>().Find("door").IsNull);
            Assert.False(ui.Tree.IsLoading);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A scene with one entity, called door.
    private static void WriteLevel(string path)
    {
        using var level = new World();
        var door = level.Spawn(LocalTransform.Identity);
        File.WriteAllBytes(path, EntityScene.FromWorld(level, new Dictionary<string, Entity> { ["door"] = door }).ToJson());
    }

    [Fact]
    public void ASystemGoesToASceneOfEntitiesBehindTheProjectsScreen()
    {
        var folder = Directory.CreateTempSubdirectory("mf-loading-screen").FullName;
        try
        {
            var path = Path.Combine(folder, "Level.mfscene");
            WriteLevel(path);
            using var ui = new UiTestTree();
            ui.Tree.LoadingScreenLook = (null, "The Game");
            var world = ui.Tree.World;
            world.SetResource(new NextLevel { Path = path });
            LoadingSystems.AddSystems(ui.Tree.Schedules);
            ui.Tick();
            var screen = ui.Tree.Overlay<LoadingScreen>()!;
            Assert.Equal("The Game", screen.Title);
            Assert.Equal(LoadingScreen.DefaultSource, screen.View.Source);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (ui.Tree.IsLoading)
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Stuck: load {screen.Load!.Stage}, fading {screen.IsFading}.");
                ui.Tick();
                Thread.Sleep(1);
            }

            Assert.False(world.Resource<SceneEntities>().Find("door").IsNull);
            Assert.Null(ui.Tree.Overlay<LoadingScreen>());
            Assert.Null(world.Resource<NextScene>().Path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

internal sealed class NextLevel
{
    public string? Path;
}

internal static partial class LoadingSystems
{
    [System]
    private static void Leave(ResMut<NextLevel> level, ResMut<NextScene> next)
    {
        if (level.Value.Path is not { } path)
            return;
        level.Value.Path = null;
        next.Value = new NextScene { Path = path, WithLoadingScreen = true };
    }
}
