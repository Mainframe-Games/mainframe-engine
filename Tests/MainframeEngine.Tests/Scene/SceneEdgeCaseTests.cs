using System.Drawing;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

using Color = System.Drawing.Color;

/// <summary>Edge cases of the tree and its scene files.</summary>
[Collection(nameof(SerialResources))]
public sealed class SceneEdgeCaseTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-scene-edge", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private readonly SceneTree _tree = new();

    public SceneEdgeCaseTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        _tree.Shutdown();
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

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    [Fact]
    public void AThrowingDeferredCallSurfacesOnceAndLaterCallsStillRun()
    {
        var ran = new List<string>();
        _tree.CallDeferred(() => ran.Add("first"));
        _tree.CallDeferred(() => throw new InvalidOperationException("boom"));
        _tree.CallDeferred(() => ran.Add("third"));

        Assert.Throws<InvalidOperationException>(_tree.FlushDeferred);
        Assert.Equal(["first"], ran);

        _tree.FlushDeferred();
        Assert.Equal(["first", "third"], ran);
    }

    [Fact]
    public void ChangeSceneToFileHoldsAndReleasesItsReference()
    {
        using var world = new World();
        world.Spawn(new LocalTransform(System.Numerics.Vector3.Zero));
        var uid = EntityScene.FromWorld(world).Save(ContentPath("Level.mfscene"));
        ResourceLoader.ClearCache();

        _tree.ChangeSceneToFile(uid);
        Assert.True(ResourceLoader.IsCached(uid));

        _tree.UnloadCurrentScene();
        Assert.False(ResourceLoader.IsCached(uid));
    }
}
