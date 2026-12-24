using System.Drawing;
using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

using Color = System.Drawing.Color;

/// <summary>
/// Scene/resource files, the loader cache and the asset database (process-wide state: serial). Each test runs
/// against a fresh project folder.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class SerializationTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-scene-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public SerializationTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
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

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    private static JsonElement Json(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    private static T Own<T>(Node root, Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        child.Owner = root;
        return child;
    }

    // ---------------------------------------------------------------------------------------------
    // Tree structure, ownership, groups, connections
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void OnlyNodesOwnedByTheRootAreSaved()
    {
        var root = new Node3D { Name = "Main" };
        var owned = Own(root, root, new Node3D { Name = "Owned" });
        Own(root, owned, new PlainNode { Name = "Nested" });
        root.AddChild(new PlainNode { Name = "Spawned" }); // runtime: no owner

        var copy = PackedScene.Pack(root).Instantiate();

        Assert.Equal(["Owned"], copy.Children.Select(c => c.Name));
        Assert.NotNull(copy.GetNodeOrNull("Owned/Nested"));
        Assert.Same(copy, copy.GetNode("Owned/Nested").Owner);
        Assert.Null(copy.Owner);
        root.Free();
        copy.Free();
    }

    [Fact]
    public void InstantiateBuildsOutsideTheTree()
    {
        var root = new Node3D { Name = "Main" };
        Own(root, root, new Timer { Name = "T", Autostart = true, WaitTime = 0.5f });
        var scene = PackedScene.Pack(root);

        var instance = scene.Instantiate();
        var timer = instance.GetNode<Timer>("T");
        Assert.False(instance.IsInsideTree);
        Assert.False(timer.IsNodeReady);
        Assert.True(timer.IsStopped); // Autostart only runs in OnReady

        var tree = new SceneTree();
        tree.Root.AddChild(instance);
        Assert.True(timer.IsNodeReady);
        Assert.Equal(0.5f, timer.TimeLeft);
        tree.Shutdown();
        root.Free();
    }

    [Fact]
    public void PersistentGroupsAndUniqueNamesAreSaved()
    {
        var root = new Node3D { Name = "Main" };
        var a = Own(root, root, new PlainNode { Name = "A" });
        a.AddToGroup("saved", persistent: true);
        a.AddToGroup("runtime");
        a.UniqueNameInOwner = true;

        var copy = PackedScene.Pack(root).Instantiate();
        var copyA = copy.GetNode("%A");
        Assert.True(copyA.IsInGroup("saved"));
        Assert.False(copyA.IsInGroup("runtime"));
        root.Free();
        copy.Free();
    }

    [Fact]
    public void PersistedConnectionsAreSavedAndRebound()
    {
        var root = new Node3D { Name = "Main" };
        var emitter = Own(root, root, new SignalNode { Name = "Emitter" });
        var receiver = Own(root, root, new SignalNode { Name = "Receiver" });
        emitter.Connect("Counted", receiver, nameof(SignalNode.OnCounted), ConnectFlags.Persist);
        emitter.Connect("Pinged", root.GetNode<SignalNode>("Receiver"), nameof(SignalNode.OnPinged)); // not persisted

        var bytes = SceneSaver.ToJson(root);
        var connections = Json(bytes).GetProperty("connections");
        Assert.Equal(1, connections.GetArrayLength());
        Assert.Equal("Emitter", connections[0].GetProperty("from").GetString());
        Assert.Equal("Receiver", connections[0].GetProperty("to").GetString());

        var copy = PackedScene.Parse(bytes).Instantiate();
        copy.GetNode<SignalNode>("Emitter").Count(7);
        copy.GetNode<SignalNode>("Emitter").Ping();
        Assert.Equal(["counted 7"], copy.GetNode<SignalNode>("Receiver").Received);
        Assert.Same(copy, copy.GetNode("Emitter").GetSignalConnections()[0].OriginScene);
        root.Free();
        copy.Free();
    }

    [Fact]
    public void DeferredAndOneShotFlagsArePersisted()
    {
        var root = new Node3D { Name = "Main" };
        var emitter = Own(root, root, new SignalNode { Name = "Emitter" });
        emitter.Connect("Counted", root.GetNode("Emitter"), nameof(SignalNode.OnCounted), ConnectFlags.Persist | ConnectFlags.OneShot);

        var copy = PackedScene.Pack(root).Instantiate();
        var connection = copy.GetNode("Emitter").GetSignalConnections().Single();
        Assert.Equal(ConnectFlags.Persist | ConnectFlags.OneShot, connection.Flags);
        root.Free();
        copy.Free();
    }

    // ---------------------------------------------------------------------------------------------
    // Nested scene instances
    // ---------------------------------------------------------------------------------------------

    private string SavePlayerScene()
    {
        var player = new Node3D { Name = "Player" };
        var hitbox = Own(player, player, new AllTypesNode { Name = "Hitbox", Int = 10 });
        var signals = Own(player, hitbox, new SignalNode { Name = "Signals" });
        signals.Connect("Pinged", signals, nameof(SignalNode.OnPinged), ConnectFlags.Persist);
        var path = ContentPath("Scenes/Player.mfscene");
        SceneSaver.Save(player, path);
        player.Free();
        return path;
    }

    [Fact]
    public void NestedInstancesStoreOnlyOverridesAndAddedChildren()
    {
        var playerPath = SavePlayerScene();
        var playerScene = ResourceLoader.Load<PackedScene>(playerPath);

        var level = new Node3D { Name = "Level" };
        var player = Own(level, level, playerScene.Instantiate());
        player.Name = "Hero";
        ((Node3D)player).Position = new Vector3(0, 0, 2);
        player.GetNode<AllTypesNode>("Hitbox").Int = 99;           // override inside the instance
        Own(level, player, new PlainNode { Name = "Hat" });         // added under the instance root
        Own(level, player.GetNode("Hitbox"), new PlainNode { Name = "Badge" }); // added deeper
        Assert.Equal("Assets/Scenes/Player.mfscene", player.SceneFilePath);

        var bytes = SceneSaver.ToJson(level);
        var file = Json(bytes);
        var entry = SceneJson.Node(file, "Hero");
        Assert.Equal(playerScene.Uid, entry.GetProperty("instance").GetString());
        Assert.Equal("Assets/Scenes/Player.mfscene", entry.GetProperty("path").GetString());
        Assert.Equal("Hero", entry.GetProperty("name").GetString());
        Assert.Equal(["Position"], entry.GetProperty("props").EnumerateObject().Select(p => p.Name));
        var overrides = entry.GetProperty("overrides");
        Assert.Equal(["Hitbox"], overrides.EnumerateObject().Select(p => p.Name));
        Assert.Equal(99, overrides.GetProperty("Hitbox").GetProperty("Int").GetInt32());
        // Added nodes are listed after the instance in tree order (Hitbox is Hero's first child), parent paths through it.
        Assert.Equal(["Level", "Hero", "Badge", "Hat"], file.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("name").GetString()));
        Assert.Equal("Hero", SceneJson.Node(file, "Hero/Hat").GetProperty("parent").GetString());
        Assert.Equal("Hero/Hitbox", SceneJson.Node(file, "Hero/Hitbox/Badge").GetProperty("parent").GetString());
        Assert.False(Json(bytes).TryGetProperty("connections", out _)); // the sub-scene owns its connection

        var copy = PackedScene.Parse(bytes).Instantiate();
        var hero = copy.GetNode<Node3D>("Hero");
        Assert.Equal(new Vector3(0, 0, 2), hero.Position);
        Assert.Equal(99, copy.GetNode<AllTypesNode>("Hero/Hitbox").Int);
        Assert.NotNull(copy.GetNodeOrNull("Hero/Hat"));
        Assert.NotNull(copy.GetNodeOrNull("Hero/Hitbox/Badge"));
        Assert.Same(copy, hero.Owner);
        Assert.Same(hero, copy.GetNode("Hero/Hitbox").Owner);     // inner nodes stay owned by the instance
        Assert.Same(copy, copy.GetNode("Hero/Hat").Owner);
        copy.GetNode<SignalNode>("Hero/Hitbox/Signals").Ping();
        Assert.Equal(["pinged"], copy.GetNode<SignalNode>("Hero/Hitbox/Signals").Received);

        level.Free();
        copy.Free();
        playerScene.Release();
    }

    [Fact]
    public void ASceneThatInstancesItselfIsRejected()
    {
        var path = ContentPath("Scenes/Loop.mfscene");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            { "format": 1, "uid": "scn_00000000aaaa",
              "root": { "type": "Node3D", "name": "Loop",
                "children": [ { "instance": "scn_00000000aaaa", "path": "Assets/Scenes/Loop.mfscene", "name": "Again" } ] } }
            """);
        AssetDatabase.Current.Register("scn_00000000aaaa", path);

        var scene = ResourceLoader.Load<PackedScene>(path);
        Assert.Throws<InvalidDataException>(() => scene.Instantiate());
    }

    // ---------------------------------------------------------------------------------------------
    // Versioning, unknown data
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void NewerFileFormatsAreRejected()
    {
        var json = Encoding.UTF8.GetBytes($$"""{ "format": {{SceneFormat.Current + 1}}, "root": { "type": "Node", "name": "N" } }""");
        Assert.Throws<InvalidDataException>(() => PackedScene.Parse(json));
        Assert.Throws<InvalidDataException>(() => PackedScene.Parse(Encoding.UTF8.GetBytes("""{ "format": 1 }""")));
        Assert.Throws<InvalidDataException>(() => PackedScene.Parse(Encoding.UTF8.GetBytes("""{ "root": { "name": "typeless" } }""")));
    }

    [Fact]
    public void TheShowcaseFixtureMatchesItsBuilderAndResavesIdentically()
    {
        var committed = Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Scenes", "Showcase.mfscene");
        if (Environment.GetEnvironmentVariable("UPDATE_TEST_ASSETS") == "1")
        {
            // The builder loads the glTF test model and the checker texture from the test output.
            AssetDatabase.Current = new AssetDatabase(AppContext.BaseDirectory);
            ShowcaseSceneBuilder.Write(committed);
            var copy = Path.Combine(AppContext.BaseDirectory, "Assets", "Scenes", "Showcase.mfscene"); // the output copy is stale
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(committed, copy, overwrite: true);
        }

        // The scene instances the glTF test model, which the test output carries, so resolve assets against the output folder.
        AssetDatabase.Current = new AssetDatabase(AppContext.BaseDirectory);
        var scene = ResourceLoader.Load<PackedScene>("Assets/Scenes/Showcase.mfscene");
        var root = scene.Instantiate<Node3D>();
        try
        {
            Assert.IsType<Camera3D>(root.GetNode("Camera"));
            Assert.Equal("Assets/Sky/sky_10_2k.png", root.GetNode<WorldEnvironment>("Environment").Sky!.Panorama);
            Assert.Equal(5, root.Children.Count(c => c is Light3D));
            Assert.NotNull(root.GetNodeOrNull<MeshInstance3D>("Column"));
            Assert.Equal(File.ReadAllText(committed).ReplaceLineEndings("\n").TrimEnd(),
                Encoding.UTF8.GetString(SceneSaver.ToJson(root, scene.Uid)).ReplaceLineEndings("\n").TrimEnd());
        }
        finally
        {
            root.Free();
            scene.Release();
        }
    }
}

[CollectionDefinition(nameof(SerialResources), DisableParallelization = true)]
public sealed class SerialResources;
