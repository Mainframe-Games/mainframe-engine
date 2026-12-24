using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Terrain;

using Terrain = MainframeEngine.Ecs.Terrain;

/// <summary>Saving a scene writes its terrain's layers next to it; loading the scene reads them back.</summary>
[Collection(nameof(SerialResources))] // process-wide asset database and loader cache
public sealed class TerrainSaveTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-terrain-save", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public TerrainSaveTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder, "Scenes"));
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
    public void ARuntimeTerrainIsNotSavedWithTheScene()
    {
        // A [Tool] node's generated terrain (no owner, like the Forest's valley in the editor) is not part of the scene:
        // saving writes neither the node nor its layers (ADR 0169).
        var root = new Node3D { Name = "World" };
        var generator = new Node3D { Name = "Valley" };
        root.AddChild(generator);
        generator.Owner = root;
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        generator.AddChild(new Terrain3D { Name = "Terrain", Data = data });

        SceneSaver.Save(root, "Assets/Scenes/world.mfscene");

        Assert.False(Directory.Exists(Path.Combine(_project, "Assets", "Scenes", "world_terrain")));
        Assert.False(data.IsExternal);
        Assert.DoesNotContain("Terrain3D", File.ReadAllText(Path.Combine(_project, "Assets", "Scenes", "world.mfscene")), StringComparison.Ordinal);
        root.Free();
    }

    [Fact]
    public void SavingTheSceneWritesTheLayersBesideItAndLoadingReadsThemBack()
    {
        var root = new Node3D { Name = "World" };
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        data.PaintSurface(new System.Numerics.Vector2(10, 10), 3, 4);
        var terrain = new Terrain3D { Name = "Terrain", Data = data, LodBias = 2f };
        root.AddChild(terrain);
        terrain.Owner = root;

        SceneSaver.Save(root, "Assets/Scenes/world.mfscene");

        var folder = Path.Combine(_project, "Assets", "Scenes", "world_terrain");
        Assert.True(File.Exists(Path.Combine(folder, TerrainData.ResourceFileName)));
        Assert.True(File.Exists(Path.Combine(folder, TerrainData.HeightmapFile)));
        Assert.True(File.Exists(Path.Combine(folder, TerrainData.SplatFile(0))));
        Assert.True(File.Exists(Path.Combine(folder, TerrainData.SplatFile(1)))); // layer 4 is in the second map
        Assert.False(File.Exists(Path.Combine(folder, TerrainData.WaterFile)));    // all default
        Assert.Equal("Assets/Scenes/world_terrain/terrain.mfres", data.ResourcePath);
        var heights = data.Heights.ToArray();
        root.Free();
        ResourceLoader.ClearCache();

        var scene = ResourceLoader.Load<PackedScene>("Assets/Scenes/world.mfscene");
        var loaded = (Node3D)scene.Instantiate();
        var loadedTerrain = (Terrain3D)loaded.GetNode("Terrain")!;
        Assert.Equal(2f, loadedTerrain.LodBias);
        Assert.NotNull(loadedTerrain.Data);
        Assert.Equal(heights, loadedTerrain.Data!.Heights.ToArray());
        Assert.Equal(4, loadedTerrain.Data.GetSurface(10, 10));
        loaded.Free();
        scene.Release();
    }

    [Fact]
    public void ASceneOfEntitiesWritesItsLayersTooAndBuildsTheGroundWhileItLoads()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        using var world = new World();
        var ground = world.Spawn(new LocalTransform(new System.Numerics.Vector3(5, 0, 0)), new Terrain(ResourceHandle.Of(data)) { LodBias = 2f });
        EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["ground"] = ground }).Save("Assets/Scenes/world.mfscene");
        Assert.Equal("Assets/Scenes/world_terrain/terrain.mfres", data.ResourcePath);
        ResourceLoader.ClearCache();

        var tree = new SceneTree();
        try
        {
            var scene = ResourceLoader.Load<EntityScene>("Assets/Scenes/world.mfscene");
            Terrains.Prepare(scene.Prefab, TestContext.Current.CancellationToken);
            var there = scene.Spawn(tree.World)["ground"];
            var loaded = tree.World.Get<Terrain>(there).Data.Value!;
            var built = loaded.Prepared;
            Assert.True(built!.IsBuilt);
            Assert.Equal(data.Heights.ToArray(), loaded.Heights.ToArray());

            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            Assert.Same(built, tree.World.Resource<Terrains>().Of(there));
            Assert.Equal((2f, new System.Numerics.Vector3(5, 0, 0)), (built.LodBias, built.Position));
            Assert.Null(loaded.Prepared);
        }
        finally
        {
            tree.Shutdown();
        }
    }

    [Fact]
    public void ResavingWritesOnlyChangedLayersIntoTheSameFolder()
    {
        var root = new Node3D { Name = "World" };
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        var terrain = new Terrain3D { Name = "Terrain", Data = data };
        root.AddChild(terrain);
        terrain.Owner = root;
        SceneSaver.Save(root, "Assets/Scenes/world.mfscene");
        var heightmap = Path.Combine(_project, "Assets", "Scenes", "world_terrain", TerrainData.HeightmapFile);
        File.WriteAllBytes(heightmap, [9, 9]); // a rewrite would replace this

        data.SetWaterDepth(new Rect2I(3, 3, 1, 1), [0.5f]);
        SceneSaver.Save(root, "Assets/Scenes/world.mfscene");
        Assert.Equal([9, 9], File.ReadAllBytes(heightmap));
        Assert.True(File.Exists(Path.Combine(_project, "Assets", "Scenes", "world_terrain", TerrainData.WaterFile)));
        root.Free();
    }
}
