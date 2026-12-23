using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class UiSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private SceneTree _tree = null!;
    private UiServer _ui = null!;
    private uint _frame;

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private void Open(bool hotReload = false)
    {
        _ui = new UiServer(options: new UiServerOptions { HotReload = hotReload, HeadlessViewport = new Vector2(1280, 720) });
        _servers.Register(_ui);
        _tree = new SceneTree(_servers);
        DemoSystems.AddTo(_tree);
        _tree.Show(DemoScenes.ById("ui")!);
        Tick(3);
    }

    private void Tick(int frames)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    private UiView Page => _tree.World.Resource<UiPages>().ViewOf(_tree.World.Resource<SceneEntities>()["showcase"])!;

    private string Reloads => Page.GetElementById("reloads")!.InnerRml;

    [Fact]
    public void ThePageShowsTheValuesOfTheSystemAndOfItsControls()
    {
        Open();
        Assert.Contains("Ada", Page.QuerySelector("#gallery strong")!.InnerRml, StringComparison.Ordinal);
        Assert.Contains("Volume 0.70", Page.GetElementById("gallery")!.InnerRml, StringComparison.Ordinal);
        Page.QuerySelector("#gallery input[type=range]")!.Value = "0.25";
        Tick(2);
        Assert.Contains("Volume 0.25", Page.GetElementById("gallery")!.InnerRml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "hot-off", "hot-on")]
    [InlineData(true, "hot-on", "hot-off")]
    public void TheHotFlagPicksWhichHintShows(bool hotReload, string shown, string hidden)
    {
        Open(hotReload);
        Assert.True(Page.GetElementById(shown)!.Bounds.Height > 0);
        Assert.True(Page.GetElementById(hidden)!.Bounds.Height == 0);
    }

    [Fact]
    public void ReloadsAreCountedUntilTheButtonResetsThem()
    {
        Open();
        Assert.Equal("0", Reloads);
        _ui.Reload(UiReloadKind.StyleSheets);
        _ui.Reload(UiReloadKind.StyleSheets);
        Tick(2);
        Assert.Equal("2", Reloads);
        Page.QuerySelector("#banner button")!.PerformClick();
        Tick(2);
        Assert.Equal("0", Reloads);
    }

    [Fact]
    public void OtherScenesDoNotCount()
    {
        Open();
        _tree.Show(DemoScenes.ById("basic_3d")!);
        Tick(1);
        _ui.Reload(UiReloadKind.StyleSheets);
        Tick(1);
        _tree.Show(DemoScenes.ById("ui")!);
        Tick(3);
        Assert.Equal("0", Reloads);
    }
}
