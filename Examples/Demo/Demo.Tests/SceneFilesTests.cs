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
            Assert.Equal(committed, Encoding.UTF8.GetString(scene.Build().ToJson(UidOf(committed))).ReplaceLineEndings());
        }
    }

    [Fact]
    public void EveryCommittedSceneHasAScenario()
    {
        // `mfe test` checks only what has one (docs/tools/scenario-tests.md).
        var tested = Directory.GetFiles(Path.Combine(DemoRoot, "Tests", "Scenarios"), "*" + FileExtensions.Scenario).Select(File.ReadAllText).ToList();
        Assert.All(DemoScenes.All, scene => Assert.Contains(tested, json => json.Contains($"\"{scene.Path}\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void SwitchingEveryTabTwiceLeavesOneScene()
    {
        // Scenes carry UI panels, so the tree needs a (headless) UI server.
        using var servers = new ServerRegistry();
        servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        var tree = new SceneTree(servers);
        var entities = new Dictionary<string, int>();
        foreach (var _ in Enumerable.Range(0, 2))
            foreach (var scene in DemoScenes.All)
            {
                tree.Show(scene);
                Assert.Same(scene, DemoScenes.CurrentIn(tree));
                Assert.True(entities.TryAdd(scene.Id, tree.World.EntityCount) || entities[scene.Id] == tree.World.EntityCount, $"{scene.Id} has others beside it");
            }

        tree.Shutdown();
    }

    private static string UidOf(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("uid").GetString()!;
}
