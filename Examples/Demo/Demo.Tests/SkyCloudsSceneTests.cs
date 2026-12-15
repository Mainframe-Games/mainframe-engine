using MainframeEngine;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class SkyCloudsSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;

    public SkyCloudsSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        _tree = new SceneTree(_servers);
        _tree.ChangeScene(SkyCloudsScene.Build());
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private WorldEnvironment Environment => _tree.CurrentScene!.GetNode<WorldEnvironment>("Environment");

    [Fact]
    public void ThePhysicalSkyHasClouds()
    {
        Assert.Equal(SkyEnvironmentType.Physical, Environment.Sky!.Mode);
        Assert.True(Environment.Sky.CloudsActive);
    }

    [Fact]
    public void TheWindDriftsTheLayer()
    {
        var before = Environment.Sky!.CloudOffset;
        var frame = 0u;
        for (var i = 0; i < 30; i++)
            TestTime.Tick(_tree, ref frame);
        Assert.NotEqual(before, Environment.Sky.CloudOffset);
    }
}
