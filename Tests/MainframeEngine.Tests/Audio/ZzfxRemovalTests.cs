using System.Text;
using MainframeEngine.Audio;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Audio;

/// <summary>
/// ZzFX left the engine (docs/design/future/remove-zzfx.md): games bring recorded sounds. A scene saved with a
/// <c>ZzfxStream</c> still loads, and no engine, Demo or test code names ZzFX any more.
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
    public void OldSceneWithZzfxStreamLoadsAsMissingResource()
    {
        var tree = new SceneTree();
        using var server = AudioTestUtil.CreateServer(tree);
        var root = PackedScene.Parse(Encoding.UTF8.GetBytes(OldScene), "old.mfscene").Instantiate();
        tree.Root.AddChild(root);
        var player = root.GetNode<AudioPlayer>("Player");

        Assert.Null(player.Stream);
        player.Play(); // nothing to play: silent, no throw
        server.Flush();
        var capture = new float[AudioTestUtil.Rate / 10 * 2];
        server.RenderNullDevice(AudioTestUtil.Rate / 10, capture);
        Assert.True(AudioTestUtil.Peak(capture, 0) < 1e-6f);
        tree.Shutdown();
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
