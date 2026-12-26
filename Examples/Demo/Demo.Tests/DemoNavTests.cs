using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;
using MainframeEngine.UI.Rml;
using Silk.NET.Input;

namespace Demo.Tests;

/// <summary>RmlUi is process-global and single-threaded: tests that create a <see cref="UiServer"/> must not run in parallel.</summary>
[CollectionDefinition(nameof(SerialRmlUi), DisableParallelization = true)]
public sealed class SerialRmlUi;

/// <summary>The nav bar over the Demo's scenes, with the input of project.mfproj and a UI without a window. The scenes stand still: only the bar has its systems.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class DemoNavTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private readonly List<int> _quits = [];
    private DemoNav _nav = null!;
    private uint _frame;

    public DemoNavTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        _tree = new SceneTree(_servers);
        _tree.Input.Map = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Input;
        _tree.QuitRequested += _quits.Add;
    }

    private RmlElement Bar => _tree.World.Resource<UiPages>().ViewOf(_nav.Page)!.Document.AsElement();

    private SceneEntities Scene => _tree.World.Resource<SceneEntities>();

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private void Start(params string[] args)
    {
        _nav = DemoNav.AddTo(_tree, args);
        Show("basic_3d");
        Tick();
    }

    private void Tick()
    {
        for (var i = 0; i < 2; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    private void Show(string id)
    {
        _tree.Show(DemoScenes.ById(id)!);
        Tick();
    }

    private void Press(Key key)
    {
        _tree.PushInput(new InputEventKey { Key = key, Pressed = true });
        _tree.PushInput(new InputEventKey { Key = key, Pressed = false });
        Tick(); // a scene change happens at the end of a frame, and the bar sees it in the next
    }

    private void Click(string selector, int index)
    {
        Bar.QuerySelectorAll(selector)[index].Click();
        Tick();
    }

    private List<string> Tabs(string selector) => [.. Bar.QuerySelectorAll(selector).Select(static it => it.InnerRml)];

    [Fact]
    public void TheBarShowsTheOpenScene()
    {
        Start();
        foreach (var id in new[] { "basic_3d", "tiles_2d", "adaptive_music" })
        {
            Show(id);
            Assert.Equal(id, _nav.ActiveId);
        }

        Assert.Equal("audio", _nav.ActiveCategory);
        Assert.Equal(["3D", "2D", "Physics", "Animation", "Audio", "UI"], Tabs(".nav-category"));
        Assert.Equal(["Audio"], Tabs(".nav-category.active"));
        Assert.Equal(["Audio 2D", "Audio 3D", "Music"], Tabs(".nav-scene"));
        Assert.Equal(["Music"], Tabs(".nav-scene.active"));
    }

    [Fact]
    public void ACategoryReopensItsLastScene()
    {
        Start();
        Show("navigation_2d");
        Show("spine");
        Click(".nav-category", DemoScenes.CategoryIndex("2d"));
        Assert.Equal("navigation_2d", _nav.ActiveId);
        Click(".nav-category", DemoScenes.CategoryIndex("audio")); // never visited: its first scene
        Assert.Equal("audio_2d", _nav.ActiveId);
    }

    [Fact]
    public void EverySceneIsReachableFromTheBar()
    {
        Start();
        var seen = new List<string>();
        for (var category = 0; category < DemoScenes.Categories.Count; category++)
        {
            Click(".nav-category", category);
            for (var i = 0; i < Tabs(".nav-scene").Count; i++)
            {
                Click(".nav-scene", i);
                seen.Add(_nav.ActiveId);
            }
        }

        Assert.Equal(DemoScenes.All.Select(static it => it.Id), seen);
    }

    [Fact]
    public void TheTabOfTheOpenSceneDoesNotStartItAgain()
    {
        Start();
        var scene = Scene;
        Click(".nav-scene", 0);
        Assert.Same(scene, Scene);
    }

    [Fact]
    public void NumberKeysOpenCategories()
    {
        Start();
        Press(Key.Number5);
        Assert.Equal("audio_2d", _nav.ActiveId);
    }

    [Fact]
    public void PageDownAndUpStepThroughTheScenes()
    {
        Start();
        Press(Key.PageDown);
        Assert.Equal(DemoScenes.All[1].Id, _nav.ActiveId);
        Press(Key.PageUp);
        Press(Key.PageUp); // wraps to the last scene
        Assert.Equal(DemoScenes.All[^1].Id, _nav.ActiveId);
    }

    [Fact]
    public void ReleasingEscapeDoesNotQuit()
    {
        Start();
        _tree.PushInput(new InputEventKey { Key = Key.Escape, Pressed = false });
        Tick();
        Assert.Empty(_quits);
    }

    [Fact]
    public void F10OpensTheSettingsMenuAndEscapeClosesItWithoutQuitting()
    {
        Start();
        Press(Key.F10);
        Assert.NotNull(SettingsMenu.Find(_tree));
        Assert.True(_tree.Paused);

        Press(Key.Escape); // the menu takes it first
        Assert.Null(SettingsMenu.Find(_tree));
        Assert.False(_tree.Paused);
        Assert.Empty(_quits);

        Press(Key.Escape); // now it is the bar's
        Assert.Equal([0], _quits);
    }

    [Fact]
    public void ABuildWithoutTheToolsHasNoButtonsForThem()
    {
        _servers.Register(new DevOverlay(_tree));
        Start();
        Assert.Empty(Tools());
    }

    [Fact]
    public void TheButtonsOpenEditModeAndStudio()
    {
        var opened = new List<string?>();
        var overlay = new DevOverlay(_tree);
        overlay.SetEditMode(() => opened.Add("edit mode"));
        overlay.SetStudio(opened.Add);
        _servers.Register(overlay);
        Start();
        Assert.Equal(["Edit", "Studio"], Tools());
        Click(".nav-tool", 0);
        Click(".nav-tool", 1);
        Click(".nav-tool", 1); // the song that is open by now stays
        Assert.Equal(["edit mode", DemoNav.Song, null], opened);
        Assert.True(File.Exists(Path.Combine(ProjectFolder(), DemoNav.Song))); // builds have no songs, so in the sources
    }

    private static string ProjectFolder([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "..");

    // What data-if hides is still in the document.
    private List<string> Tools() => [.. Bar.QuerySelectorAll(".nav-tool").Where(static it => it.Bounds.Width > 0f).Select(static it => it.InnerRml)];

    [Fact]
    public void TheArgumentsHideTheBarAndOpenTheSettings()
    {
        Start(DemoNav.CleanArg, "--settings");
        Assert.NotNull(SettingsMenu.Find(_tree));
        Assert.False(_tree.World.Read<UiPage>(_nav.Page).Visible);
        Assert.False(_tree.World.Read<UiPage>(Scene["panel"]).Visible);
    }

    [Fact]
    public void TheBarAndTheSettingsMenuAreTranslated()
    {
        var locales = Path.Combine(AppContext.BaseDirectory, "Assets", "locale");
        Tr.Configure(new LocalizationOptions { LocaleDirectory = locales }, "en");
        try
        {
            Start();
            Assert.Contains("es", _tree.World.Resource<UiPages>()[_nav.Page].List<string>("locales"));
            _tree.World.SendEvent(new UiAction(_nav.Page, "locale", "es")); // what the language picker sends
            Tick();
            Tick();
            Assert.Equal("es", Tr.CurrentLocale);
            Assert.Equal(["Animación"], Tabs(".nav-category")[3..4]);

            Click("#nav-settings", 0);
            var text = SettingsMenu.Find(_tree)!.View.QuerySelector("#settings")!.InnerRml;
            Assert.Contains("Ajustes", text, StringComparison.Ordinal);
            Assert.Contains("Controles", text, StringComparison.Ordinal);
            Assert.Contains("Predeterminados", text, StringComparison.Ordinal);

            Tr.SetLocale("qps");
            Tick();
            var pseudo = SettingsMenu.Find(_tree)!.View.QuerySelector("#settings")!.InnerRml;
            Assert.DoesNotContain(">Controls<", pseudo, StringComparison.Ordinal);
            Assert.DoesNotContain("Ajustes", pseudo, StringComparison.Ordinal);
        }
        finally
        {
            Tr.Configure(new LocalizationOptions(), "en");
        }
    }
}
