using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class SpineSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public SpineSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        _tree = new SceneTree(_servers);
        _tree.Root.SetSize(new Vector2(1280, 720));
        DemoSystems.AddTo(_tree);
        _tree.Show(DemoScenes.ById("spine")!);
        Tick();
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private World World => _tree.World;

    private Entity this[string id] => World.Resource<SceneEntities>()[id];

    private SpineModel Model => World.Read<SpineFigure>(this["spineBoy"]).Model.Value!;

    private LocalTransform Place => World.Read<LocalTransform>(this["spineBoy"]);

    private bool SeenIn3D => RenderServer.GetRenderCamera(_tree.Root, new Extent2D(1280, 720)) is PerspectiveCamera;

    private void Tick() => TestTime.Tick(_tree, ref _frame);

    private void Choose<T>(string name, T value)
    {
        World.Resource<UiPages>()[this["panel"]].Set(name, value);
        Tick();
    }

    private void AssertIn3D()
    {
        Assert.True(SeenIn3D);
        Assert.Equal(new LocalTransform(Vector3.Zero), Place);
        Assert.Equal(SpineSystems.Scale3D, Model.Scale);
        Assert.Equal(SpineSystems.Sun3D, World.Read<LocalTransform>(this["sun"]).Rotation);
        Assert.True(World.Read<MeshInstance>(this["wall"]).Visible);
    }

    [Fact]
    public void TheSceneStartsIn3D() => AssertIn3D();

    [Fact]
    public void The2DModeSeesHimWithThe2DCameraAndTurnsHimOver()
    {
        Choose("mode2d", true);
        Assert.IsType<OrthographicCamera>(RenderServer.GetRenderCamera(_tree.Root, new Extent2D(1280, 720)));
        Assert.Equal(SpineSystems.Place2D, Place);
        Assert.Equal(SpineSystems.Scale2D, Model.Scale);
        Assert.Equal(SpineSystems.Sun2D, World.Read<LocalTransform>(this["sun"]).Rotation);
        Assert.False(World.Read<MeshInstance>(this["wall"]).Visible);

        Choose("mode2d", false);
        AssertIn3D();
    }

    [Fact]
    public void ChoosingAnAnimationPlaysIt()
    {
        Choose("animation", "run");
        Assert.Equal("run", World.Resource<SpineFigures>().StateOf(this["spineBoy"])!.GetTrack(0).Animation.Name);
    }

    [Fact]
    public void TheShadowIsShapedUnlessTurnedOff()
    {
        Assert.Equal(SpineModel.DefaultShadowAlphaThreshold, Model.ShadowAlphaThreshold);
        Choose("shaped", false);
        Assert.Equal(0f, Model.ShadowAlphaThreshold);
    }

    [Fact]
    public void ABillboardTurnsHimBackOnlyIn3D()
    {
        Choose("turned", true);
        Choose("billboard", "fixed_y");
        Assert.Equal(SpineSystems.Away, Place.Rotation);
        Assert.Equal(BillboardMode.FixedY, Model.Billboard);

        Choose("mode2d", true); // he is turned over: no billboard, no turn
        Assert.Equal(BillboardMode.Disabled, Model.Billboard);
        Assert.Equal(SpineSystems.Place2D, Place);

        Choose("mode2d", false);
        Assert.Equal(BillboardMode.FixedY, Model.Billboard);
        Assert.Equal(SpineSystems.Away, Place.Rotation);
        Choose("billboard", "enabled");
        Assert.Equal(BillboardMode.Enabled, Model.Billboard);
    }
}
