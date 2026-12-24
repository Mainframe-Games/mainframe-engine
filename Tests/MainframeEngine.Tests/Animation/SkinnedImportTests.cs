using System.Numerics;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation;

/// <summary>
/// ADR 0207/0208: the generated Blender-style character imports to a <see cref="Skeleton3D"/>, a skinned
/// <see cref="MeshInstance3D"/> with a <see cref="Skin"/>, and an <see cref="AnimationPlayer"/> with its ten clips (loop
/// modes and events from the glTF extras and the <c>.mfmeta</c>); the clips evaluate and the CPU skinning reference follows.
/// </summary>
/// <remarks>Needs the Assimp native library.</remarks>
[Collection(nameof(SerialResources))]
public sealed class SkinnedImportTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-skinned-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private const string ModelPath = "Assets/Models/Character/" + SkinnedCharacter.File;

    public SkinnedImportTests()
    {
        SkinnedCharacter.Write(Path.Combine(_project, "Assets", "Models", "Character"));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        try
        {
            Directory.Delete(_project, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TheCommittedCharacterMatchesTheGenerator()
    {
        if (Environment.GetEnvironmentVariable("UPDATE_TEST_ASSETS") == "1")
            SkinnedCharacter.Write(Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Models", "Character"));
        var committed = Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "Character");
        var generated = Path.Combine(_project, "Assets", "Models", "Character");
        foreach (var file in new[] { SkinnedCharacter.File, SkinnedCharacter.File + ".mfmeta" })
            Assert.True(File.ReadAllBytes(Path.Combine(committed, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(generated, file))),
                $"{file} differs from the generator: run it with UPDATE_TEST_ASSETS=1 (SkinnedCharacter.Write into Tests/Assets/Models/Character).");
    }

    [Fact]
    public void ClipSettingsRoundTripThroughTheMeta()
    {
        var settings = new ModelImportSettings
        {
            Clips =
            [
                new ModelClipSettings { Name = "run", Loop = AnimationLoopMode.PingPong, Rename = "jog" },
                new ModelClipSettings { Name = "swing", Events = [new ModelClipEvent("Hit", 0.25f)] },
            ],
        };
        var read = ModelImportSettings.FromMeta(new AssetMeta { Importer = "model", Settings = settings.ToMetaSettings() });
        Assert.Equal(settings, read);
        Assert.Equal(AnimationLoopMode.PingPong, read.FindClip("run")!.Loop);
        Assert.Equal("Hit", read.FindClip("swing")!.Events![0].Name);
    }

    [Fact]
    public void ClipNamesLoseTheArmaturePrefixAndLoopSuffixes()
    {
        Assert.Equal("run", ModelImporter.CleanClipName("Armature|run", 0, out var loop));
        Assert.False(loop);
        Assert.Equal("walk", ModelImporter.CleanClipName("walk-loop", 0, out loop));
        Assert.True(loop);
        Assert.Equal("idle", ModelImporter.CleanClipName("Rig|idle_cycle", 0, out loop));
        Assert.True(loop);
        Assert.Equal("Animation3", ModelImporter.CleanClipName("", 3, out _));
    }
}
