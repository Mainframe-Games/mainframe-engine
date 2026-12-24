using System.Drawing;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

using Color = System.Drawing.Color;

/// <summary>Edge cases of the tree and the scene files (callbacks that mutate the tree, re-saves, versions).</summary>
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
    public void FreeingItselfFromOnExitTreeIsDeferred()
    {
        var parent = new PlainNode { Name = "Parent" };
        var child = new LoggingNode { Name = "Child" };
        parent.AddChild(child);
        _tree.Root.AddChild(parent);
        child.Log = [];

        var selfFreeing = new SelfFreeingNode();
        parent.AddChild(selfFreeing);

        _tree.Root.RemoveChild(parent); // selfFreeing.OnExitTree calls Free()
        Assert.False(selfFreeing.IsFreed);
        Assert.Same(parent, selfFreeing.Parent);
        parent.Free();
        Assert.True(selfFreeing.IsFreed);
    }

    [Fact]
    public void RemovingAnEarlierSiblingDuringEnterTreeDoesNotSkipTheNextOne()
    {
        var parent = new PlainNode { Name = "Parent" };
        var a = new LoggingNode { Name = "A" };
        var b = new LoggingNode { Name = "B" };
        var c = new LoggingNode { Name = "C" };
        parent.AddChild(a);
        parent.AddChild(b);
        parent.AddChild(c);
        b.OnEnterAction = _ => parent.RemoveChild(a);

        _tree.Root.AddChild(parent);

        Assert.True(c.IsInsideTree);
        Assert.True(c.IsNodeReady);
        Assert.False(a.IsInsideTree);
        a.Free();
    }

    [Fact]
    public void AutoRenameOnReparentKeepsUniqueNamesResolvable()
    {
        var root = new PlainNode { Name = "Root" };
        var a = new PlainNode { Name = "A" };
        var b = new PlainNode { Name = "B" };
        root.AddChild(a);
        root.AddChild(b);
        a.AddChild(new PlainNode { Name = "Gun" });
        var gun = new PlainNode { Name = "Gun" };
        b.AddChild(gun);
        a.Owner = root;
        b.Owner = root;
        gun.Owner = root;
        gun.UniqueNameInOwner = true;

        gun.Reparent(a); // collides with a's "Gun" → "Gun2"
        Assert.Equal("Gun2", gun.Name);
        Assert.Same(gun, root.GetNode("%Gun2"));
        Assert.Null(root.GetNodeOrNull("%Gun"));

        gun.Free();
        Assert.Null(root.GetNodeOrNull("%Gun2"));

        var clash = new PlainNode { Name = "Unique" };
        root.AddChild(clash);
        clash.Owner = root;
        clash.UniqueNameInOwner = true;
        var other = new PlainNode { Name = "Other" };
        a.AddChild(other); // a different parent: only the owner's unique-name registry can clash
        other.Owner = root;
        other.UniqueNameInOwner = true;
        Assert.Throws<InvalidOperationException>(() => other.Name = "Unique");
        Assert.Equal("Other", other.Name); // unchanged after the failed rename
        root.Free();
    }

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
    public void OnlyOneCameraKeepsTheCurrentFlag()
    {
        var a = new Camera3D { Name = "A" };
        var b = new Camera3D { Name = "B" };
        _tree.Root.AddChild(a);
        _tree.Root.AddChild(b);

        a.Current = true;
        b.Current = true;
        Assert.False(a.Current);
        Assert.Same(b, _tree.Root.ActiveCamera3D);

        a.Current = true;
        Assert.Same(a, _tree.Root.ActiveCamera3D);
        Assert.False(b.Current);

        var late = new Camera3D { Name = "Late", Current = true };
        _tree.Root.AddChild(late);
        Assert.Same(late, _tree.Root.ActiveCamera3D);
        Assert.False(a.Current);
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

    private sealed class SelfFreeingNode : Node
    {
        protected override void OnExitTree() => Free();
    }
}
