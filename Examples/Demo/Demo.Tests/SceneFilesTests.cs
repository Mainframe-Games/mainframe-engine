using System.Text;
using MainframeEngine;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class SceneFilesTests
{
    private static string DemoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void CommittedScenesMatchTheBuilders()
    {
        foreach (var scene in DemoScenes.All)
        {
            var committed = File.ReadAllText(Path.Combine(DemoRoot, scene.Path)).ReplaceLineEndings();
            Assert.Equal(committed, Encoding.UTF8.GetString(scene.ToJson(UidOf(committed))).ReplaceLineEndings());
        }
    }

    [Fact]
    public void SwitchingEveryTabTwiceLeavesOneScene()
    {
        // Scenes carry UI panels, so the tree needs a (headless) UI server.
        using var servers = new ServerRegistry();
        servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        var tree = new SceneTree(servers);
        foreach (var _ in Enumerable.Range(0, 2))
            foreach (var scene in DemoScenes.All)
            {
                tree.Show(scene);
                Assert.Same(scene, DemoScenes.CurrentIn(tree));
                Assert.Equal(scene.Nodes is null ? 0 : 1, tree.Root.Children.Count(c => DemoScenes.ByRootName(c.Name) is not null));
            }

        tree.Shutdown();
    }

    private static string UidOf(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("uid").GetString()!;
}
