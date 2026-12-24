using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Model files as entities, spawned by code and within scene files (docs/assets/entity-scenes.md#models).</summary>
/// <remarks>Needs the Assimp native library.</remarks>
[Collection(nameof(SerialResources))]
public sealed class ModelEntityTests : IDisposable
{
    private const string ModelPath = "Assets/Models/Character/" + SkinnedCharacter.File;
    private const string ScenePath = "Assets/Scenes/Camp.mfscene";

    private readonly string _project = Directory.CreateTempSubdirectory("mf-model-entities").FullName;
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public ModelEntityTests()
    {
        SkinnedCharacter.Write(Path.Combine(_project, "Assets", "Models", "Character"));
        Directory.CreateDirectory(Path.Combine(_project, "Assets", "Scenes"));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_project, recursive: true);
    }

    private static Node3D Nodes()
    {
        var root = (Node3D)ModelImporter.ImportNodes(ModelPath, ModelImportSettings.FromMeta(AssetDatabase.Current.ReadOrCreateMeta(AssetDatabase.Current.ToAbsolutePath(ModelPath), create: false)));
        root.SceneFilePath = ModelPath;
        return root;
    }

    private static Entity Skeleton(World world, SceneEntities entities)
    {
        foreach (var entity in entities.All)
        {
            if (world.Has<Skeleton>(entity))
                return entity;
        }

        throw new InvalidOperationException("no skeleton");
    }

    [Fact]
    public void AModelSpawnsWithItsClipsOnItsRoot()
    {
        var model = ResourceLoader.Load<EntityScene>(ModelPath);
        Assert.Same(model, ResourceLoader.Load<EntityScene>(ModelPath));
        var tree = new SceneTree(new ServerRegistry());
        var world = tree.World;
        var hero = model.Spawn(world);
        world.Spawn(model.Prefab, [new LocalTransform(Vector3.Zero), new LocalTransform(Vector3.UnitX)]);
        var root = hero.All[0];
        Assert.False(world.Has<Parent>(root));
        var bones = Skeleton(world, hero);
        world.Get<Animator>(root).Play(SkinnedCharacter.Clips[0]);

        // The same pose as the model of nodes.
        var node = Nodes();
        tree.Root.AddChild(node);
        var player = node.Children.OfType<AnimationPlayer>().Single();
        player.CallbackModeProcess = AnimationCallbackMode.Manual;
        player.Play(SkinnedCharacter.Clips[0]);
        player.Advance(0);
        for (var i = 0; i < 20; i++)
        {
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            if (i > 0)
                player.Advance(1f / 60f);
        }

        var skeleton = node.Children.OfType<Skeleton3D>().Single();
        var pose = world.Skeletons.PoseOf(bones)!;
        Assert.Equal(skeleton.GetBoneCount(), pose.BoneCount);
        for (var i = 0; i < pose.BoneCount; i++)
            Assert.True(Vector3.Distance(skeleton.GetBoneGlobalPose(i).Origin, pose.GlobalOf(i).Origin) < 1e-3f, skeleton.GetBoneName(i));
        Assert.Contains(hero.All.ToArray(), entity => world.Has<Skinned>(entity) && world.Read<Skinned>(entity).Skeleton == bones);

        model.Release();
        model.Release();
        Assert.NotSame(model, ResourceLoader.Load<EntityScene>(ModelPath)); // nothing kept it
        tree.Shutdown();
    }

    [Fact]
    public void ASceneOfNodesKeepsItsModelsAndWhatItChangedOnThem()
    {
        var root = new Node3D { Name = "Camp" };
        var guard = Nodes();
        guard.Name = "Guard";
        guard.Position = new Vector3(3f, 0f, 0f);
        root.AddChild(guard);
        var player = guard.Children.OfType<AnimationPlayer>().Single();
        player.Autoplay = SkinnedCharacter.Clips[1];
        player.SpeedScale = 0.5f;
        var bones = guard.Children.OfType<Skeleton3D>().Single();
        var hat = new BoneAttachment3D { Name = "Hat", BoneName = bones.GetBoneName(1) };
        bones.AddChild(hat);
        var other = Nodes();
        other.Name = "Other";
        other.Visible = false;
        root.AddChild(other);

        var camping = NodeTwins.Of(root);
        camping.GetNodeOrNull($"Guard/{bones.Name}/Hat")!.AddChild(new MainframeEngine.Upgrade.OmniLight3D { Name = "Lamp", Energy = 7f });
        var scene = MainframeEngine.Upgrade.NodeSceneConverter.Convert(camping, out var problems);
        Assert.Empty(problems);
        scene!.Save(ScenePath);
        var json = File.ReadAllText(Path.Combine(_project, ScenePath));
        Assert.Contains(ModelPath, json, StringComparison.Ordinal);
        Assert.DoesNotContain("ArrayMesh", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Rig\"", json, StringComparison.Ordinal);
        Assert.True(json.Length < 3000, json);

        var loaded = EntityScene.Parse(File.ReadAllBytes(Path.Combine(_project, ScenePath)));
        using var world = new World();
        var camp = loaded.Spawn(world);
        world.PropagateTransforms();
        Assert.Equal(new Vector3(3f, 0f, 0f), world.Read<GlobalTransform>(camp["Guard"]).Translation);
        var animator = world.Read<Animator>(camp["Guard"]);
        Assert.Equal((SkinnedCharacter.Clips[1], 0.5f), (animator.Clip.Value, animator.Speed));
        Assert.Equal(camp[$"Guard/{bones.Name}"], animator.Skeleton);
        Assert.NotNull(animator.Library.Value!.Get(SkinnedCharacter.Clips[2]));
        Assert.True(world.Read<Animator>(camp["Other"]).Clip.IsEmpty);
        Assert.Equal(camp[$"Guard/{bones.Name}"], world.Read<Parent>(camp["Hat"]).Value);
        Assert.Equal(7f, world.Read<OmniLightSource>(camp["Lamp"]).Energy);
        foreach (var (name, visible) in new[] { ("Guard/", true), ("Other/", false) })
        {
            var meshes = loaded.Ids.Keys.Where(id => id.StartsWith(name, StringComparison.Ordinal) && world.Has<MeshInstance>(camp[id])).ToList();
            Assert.NotEmpty(meshes);
            Assert.All(meshes, id => Assert.Equal(visible, world.Read<MeshInstance>(camp[id]).Visible));
        }

        // Saved again it is the same file, though it was not made from nodes this time.
        Assert.Equal(json, System.Text.Encoding.UTF8.GetString(loaded.ToJson(loaded.Uid)));
        Assert.Throws<InvalidOperationException>(() => ResourceLoader.Load<EntityScene>(ModelPath).Save(ScenePath));
    }

    [Fact]
    public void ALevelBuiltInCodeKeepsItsModelsAsReferences()
    {
        var guard = ResourceLoader.Load<EntityScene>(ModelPath);
        using var world = new World();
        var first = guard.Spawn(world);
        var second = guard.Spawn(world);
        var root = guard.Ids.Single(pair => pair.Value == guard.Prefab.Root).Key;
        var bones = guard.Ids.Keys.Single(id => world.Has<Skeleton>(first[id]));
        var post = world.Spawn(new LocalTransform(new Vector3(3f, 0f, 0f)), new Walker(first[bones]));
        world.Add(first[root], new Parent(post));
        world.Add(first[bones], new Ragdoll { HoldStrength = 1f });
        var ids = new Dictionary<string, Entity> { ["post"] = post, ["guard"] = first[root] };

        var level = EntityScene.FromWorld(world, ids, scenes: [first, second]);
        var json = System.Text.Encoding.UTF8.GetString(level.ToJson());
        Assert.Contains(ModelPath, json, StringComparison.Ordinal);
        Assert.DoesNotContain("ArrayMesh", json, StringComparison.Ordinal);

        using var other = new World();
        var loaded = EntityScene.Parse(System.Text.Encoding.UTF8.GetBytes(json)).Spawn(other);
        Assert.Equal(loaded["post"], other.Read<Parent>(loaded["guard"]).Value);
        Assert.Equal(loaded[$"guard/{bones}"], other.Read<Walker>(loaded["post"]).Skeleton);
        Assert.Equal(1f, other.Read<Ragdoll>(loaded[$"guard/{bones}"]).HoldStrength);
        Assert.Equal(1 + (2 * guard.Prefab.Count), loaded.All.Length);

        world.Spawn(new LocalTransform(Vector3.Zero), new Parent(post));
        world.Spawn(new LocalTransform(Vector3.One));
        using var third = new World();
        var loose = EntityScene.FromWorld(world).Spawn(third); // without a root of its own
        Assert.Throws<ArgumentException>(() => EntityScene.FromWorld(third, scenes: [loose]));
    }

    [Fact]
    public void ANodeTakenOutOfAModelIsAProblem()
    {
        var root = new Node3D { Name = "Camp" };
        var guard = Nodes();
        root.AddChild(guard);
        guard.RemoveChild(guard.Children.OfType<Skeleton3D>().Single());
        Assert.Null(NodeTwins.Convert(root, out var problems));
        Assert.Contains(problems, problem => problem.Contains("taken out", StringComparison.Ordinal));
    }
}
