using System.Text;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Upgrade;

namespace MainframeEngine.Tests.Audio;

/// <summary>
/// ZzFX left the engine (docs/proposals/remove-zzfx.md): games bring recorded sounds. A scene saved with a
/// <c>ZzfxStream</c> still upgrades, and no engine, Demo or test code names ZzFX any more.
/// </summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class ZzfxRemovalTests
{
    private const string OldScene = """
        {
          "format": 2,
          "resources": {
            "ZzfxStream_1": { "type": "ZzfxStream", "props": { "ResourceName": "Chime", "Frequency": 1646 } }
          },
          "nodes": [
            { "name": "Root", "type": "Node" },
            { "name": "Player", "parent": ".", "type": "AudioPlayer", "props": { "Stream": { "res": "ZzfxStream_1" } } }
          ]
        }
        """;

    [Fact]
    public void OldSceneWithZzfxStreamIsUpgradedWithoutItsSound()
    {
        var scene = NodeSceneConverter.Convert(NodeScene.Parse(Encoding.UTF8.GetBytes(OldScene)), out var problems);
        Assert.Empty(problems);
        using var world = new World();
        Assert.Null(world.Read<AudioEmitter>(scene!.Spawn(world)["Player"]).Stream.Value);
    }

    [Fact]
    public void NoZzfxReferencesRemain()
    {
        var repo = TestPaths.RepositoryRoot();
        var self = Path.Combine(repo, "Tests", "MainframeEngine.Tests", "Audio", "ZzfxRemovalTests.cs");
        string[] extensions = [".cs", ".rml", ".rcss", ".mfscene", ".mfres", ".json", ".csproj", ".props", ".targets"];
        var hits = new List<string>();
        foreach (var folder in new[] { "MainframeEngine", Path.Combine("Examples", "Demo"), "Tests" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, folder), "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(repo, file).Replace('\\', '/');
                if (file == self || relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)
                    || !extensions.Contains(Path.GetExtension(file)))
                    continue;
                if (File.ReadAllText(file).Contains("zzfx", StringComparison.OrdinalIgnoreCase))
                    hits.Add(relative);
            }
        }

        Assert.True(hits.Count == 0, "ZzFX was removed from the engine; these files still name it:\n" + string.Join("\n", hits));
    }
}
