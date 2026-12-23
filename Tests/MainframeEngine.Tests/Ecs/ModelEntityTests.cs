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
        Assert.IsType<PackedScene>(ResourceLoader.Load(ModelPath)); // nodes can still have it
        var tree = new SceneTree(new ServerRegistry());
        var world = tree.World;
        var hero = model.Spawn(world);
        world.Spawn(model.Prefab, [new LocalTransform(Vector3.Zero), new LocalTransform(Vector3.UnitX)]);
        var root = hero.All[0];
        Assert.False(world.Has<Parent>(root));
        var bones = Skeleton(world, hero);
        world.Get<Animator>(root).Play(SkinnedCharacter.Clips[0]);

        // The same pose as the model of nodes.
        var node = ResourceLoader.Load<PackedScene>(ModelPath).Instantiate();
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
        Assert.Same(model, ResourceLoader.Load<EntityScene>(ModelPath)); // the nodes' references keep it
        tree.Shutdown();
    }

    [Fact]
    public void ASceneOfNodesKeepsItsModelsAndWhatItChangedOnThem()
    {
        var root = new Node3D { Name = "Camp" };
        var guard = ResourceLoader.Load<PackedScene>(ModelPath).Instantiate<Node3D>();
        guard.Name = "Guard";
        guard.Position = new Vector3(3f, 0f, 0f);
        root.AddChild(guard);
        var player = guard.Children.OfType<AnimationPlayer>().Single();
        player.Autoplay = SkinnedCharacter.Clips[1];
        player.SpeedScale = 0.5f;
        var bones = guard.Children.OfType<Skeleton3D>().Single();
        var hat = new BoneAttachment3D { Name = "Hat", BoneName = bones.GetBoneName(1) };
        hat.AddChild(new OmniLight3D { Name = "Lamp", Energy = 7f });
        bones.AddChild(hat);
        var other = ResourceLoader.Load<PackedScene>(ModelPath).Instantiate<Node3D>();
        other.Name = "Other";
        other.Visible = false;
        root.AddChild(other);

        var scene = NodeSceneConverter.Convert(root, out var problems);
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
    public void ANodeTakenOutOfAModelIsAProblem()
    {
        var root = new Node3D { Name = "Camp" };
        var guard = ResourceLoader.Load<PackedScene>(ModelPath).Instantiate<Node3D>();
        root.AddChild(guard);
        guard.RemoveChild(guard.Children.OfType<Skeleton3D>().Single());
        Assert.Null(NodeSceneConverter.Convert(root, out var problems));
        Assert.Contains(problems, problem => problem.Contains("taken out", StringComparison.Ordinal));
    }
}
