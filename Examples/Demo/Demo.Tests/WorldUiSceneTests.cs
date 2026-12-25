using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class WorldUiSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public WorldUiSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _tree = new SceneTree(_servers);
        _tree.Input.Map = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Input;
        _tree.Root.SetSize(new Vector2(1280, 720));
        DemoSystems.AddTo(_tree);
        _tree.Show(DemoScenes.ById("world_ui")!);
        Tick(3);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private World World => _tree.World;

    private Entity this[string id] => World.Resource<SceneEntities>()[id];

    private UiView Page(string id) => World.Resource<UiPages>().ViewOf(this[id])!;

    private void Tick(int frames)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    private void Press(Key key)
    {
        _tree.PushInput(new InputEventKey { Key = key, Pressed = true });
        _tree.PushInput(new InputEventKey { Key = key, Pressed = false });
        Tick(3);
    }

    [Fact]
    public void WalkersMoveWithTheirNameplatesAndHealthBars()
    {
        var before = World.Read<LocalTransform>(this["nell"]).Translation;
        var health = World.Read<UiMarker>(this["nell"]).Value;
        Tick(60);
        Assert.True(World.Read<LocalTransform>(this["nell"]).Translation.X > before.X + 0.3f);
        Assert.True(World.Read<UiMarker>(this["nell"]).Value < health);
        Assert.Contains("Nell", Page("markers").Document.AsElement().InnerRml, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSwitchesOfThePageAreFollowed()
    {
        var switches = Page("panel").Document.AsElement().QuerySelectorAll("input");
        Assert.Equal(4, switches.Length);
        var style = World.Read<UiMarker>(this["ada"]).Style.Value!;
        Assert.Equal((MarkerOcclusion.Physics, true, 0f), (style.Occlusion, style.ScaleWithDistance, World.Read<TextLabel>(this["adaTag"]).Color.A));
        var camera = World.Read<LocalTransform>(this["camera"]);
        foreach (var it in switches)
            it.Click();
        Tick(10);
        Assert.Equal((MarkerOcclusion.None, false, 1f), (style.Occlusion, style.ScaleWithDistance, World.Read<TextLabel>(this["adaTag"]).Color.A));
        Assert.NotEqual(camera.Translation, World.Read<LocalTransform>(this["camera"]).Translation);
    }

    [Fact]
    public void TheButtonOfTheTerminalOpensTheGateAndClosesIt()
    {
        var closed = World.Read<LocalTransform>(this["gate"]).Translation.Y;
        Page("screen").GetElementById("toggle")!.PerformClick();
        Tick(120);
        Assert.Equal(closed + 3.2f, World.Read<LocalTransform>(this["gate"]).Translation.Y, 3);
        Assert.Contains("Gate open", Page("screen").QuerySelector(".status.open")!.InnerRml, StringComparison.Ordinal);
        Page("screen").GetElementById("toggle")!.PerformClick();
        Tick(120);
        Assert.Equal(closed, World.Read<LocalTransform>(this["gate"]).Translation.Y, 3);
    }

    [Fact]
    public void TabAimsACrosshairAtTheTerminalAndUseClicksIt()
    {
        var before = World.Read<LocalTransform>(this["camera"]).Rotation;
        Assert.Equal(PanelInputMode.Mouse, World.Read<UiPanel>(this["screen"]).InputMode);
        Press(Key.Tab);
        Assert.Equal(PanelInputMode.Crosshair, World.Read<UiPanel>(this["screen"]).InputMode);
        Assert.Equal(this["screen"], World.Resource<UiPages>().PointedAt);
        Press(Key.E);
        Assert.Equal(this["screen"], World.Resource<UiPages>().Focused);
        Press(Key.Tab);
        Assert.Equal(PanelInputMode.Mouse, World.Read<UiPanel>(this["screen"]).InputMode);
        Assert.Equal(before, World.Read<LocalTransform>(this["camera"]).Rotation);
    }
}
