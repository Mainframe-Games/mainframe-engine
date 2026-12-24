using System.Drawing;
using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

using Color = System.Drawing.Color;

/// <summary>
/// Assimp import of the generated glTF test model into entities with meshes, materials and textures; the
/// import cache; model import settings; models instanced from scene files.
/// </summary>
/// <remarks>Needs the Assimp native library (Silk.NET.Assimp's runtime package).</remarks>
[Collection(nameof(SerialResources))]
public sealed class ModelImportTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-model-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private const string ModelPath = "Assets/Models/TestModel/" + TestModel.GltfFile;

    public ModelImportTests()
    {
        TestModel.Write(Path.Combine(_project, "Assets", "Models", "TestModel"));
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
    public void AssimpIsAlsoLookedUpInThisRidsRuntimesFolder()
    {
        // Silk.NET alone misses runtimes/linux-x64/native on distros newer than its RID graph (Ubuntu 24.04).
        Assert.Contains(ModelImporter.AssimpLibraryNames(), name => Path.IsPathRooted(name) && File.Exists(name));
    }

    [Fact]
    public void GltfImportsAsEntitiesWithMeshesAndMaterials()
    {
        var scene = ResourceLoader.Load<EntityScene>(ModelPath);
        Assert.Equal((TestModel.ModelUid, ModelPath), (scene.Uid, scene.ResourcePath));
        using var world = new World();
        var model = scene.Spawn(world);
        Entity root = model["test_model"], box = model["Base"], pillar = model["Pillar"], banner = model["Banner"], empty = model["Empty"];

        Assert.Equal([root, box, pillar, banner, empty], model.All.ToArray());
        Assert.False(world.Has<Parent>(root));
        Assert.Equal((root, box, pillar, root), (world.Read<Parent>(box).Value, world.Read<Parent>(pillar).Value, world.Read<Parent>(banner).Value, world.Read<Parent>(empty).Value));
        AssertNear(new Vector3(0, 0.5f, 0), world.Read<LocalTransform>(box).Translation);
        var boxMesh = Assert.IsType<ArrayMesh>(world.Read<MeshInstance>(box).Mesh.Value);
        Assert.Equal(1, boxMesh.SurfaceCount);
        var expectedBox = new BoxMesh().GetSurface(0);
        var surface = boxMesh.GetSurface(0);
        Assert.Equal(expectedBox.IndexCount, surface.IndexCount);
        Assert.Equal(expectedBox.VertexCount, surface.VertexCount);
        Assert.Equal(new Aabb(new Vector3(-0.5f), new Vector3(0.5f)), boxMesh.Bounds);
        // UVs keep glTF's top-left origin (Assimp's FlipUVs undoes its own flip): every (position, uv) pair survives.
        for (var i = 0; i < expectedBox.VertexCount; i++)
        {
            var match = Enumerable.Range(0, surface.VertexCount).Any(j =>
                Vector3.Distance(surface.Positions[j], expectedBox.Positions[i]) < 1e-5f &&
                Vector2.Distance(surface.UVs[j], expectedBox.UVs[i]) < 1e-5f &&
                Vector3.Distance(surface.Normals[j], expectedBox.Normals[i]) < 1e-4f);
            Assert.True(match, $"vertex {i} ({expectedBox.Positions[i]}, uv {expectedBox.UVs[i]}) not found");
        }

        var checker = Assert.IsType<StandardMaterial3D>(surface.Material);
        Assert.Equal("Checker", checker.ResourceName);
        Assert.NotNull(checker.AlbedoTexture);
        Assert.Equal(TestModel.TextureUid, checker.AlbedoTexture!.Uid);
        Assert.Equal(TextureFilter.Nearest, checker.AlbedoTexture.ImportSettings.Filter); // the PNG's own .mfmeta
        Assert.Equal((8, 8), (checker.AlbedoTexture.Width, checker.AlbedoTexture.Height));
        Assert.Equal(AlphaMode.Opaque, checker.Transparency);

        Assert.Same(boxMesh, world.Read<MeshInstance>(pillar).Mesh.Value); // the same glTF mesh → one shared ArrayMesh
        var place = world.Read<LocalTransform>(pillar);
        AssertNear(new Vector3(0, 1, 0), place.Translation);
        AssertNear(new Vector3(0.5f, 1, 0.5f), place.Scale);
        AssertNear(Vector3.Normalize(new Vector3(1, 0, -1)), Vector3.Transform(Vector3.UnitX, place.Rotation)); // 45 degrees about Y

        var bannerMesh = Assert.IsType<ArrayMesh>(world.Read<MeshInstance>(banner).Mesh.Value);
        Assert.Equal(2, bannerMesh.SurfaceCount); // two primitives → two surfaces
        var red = (StandardMaterial3D)bannerMesh.GetSurfaceMaterial(0)!;
        var glass = (StandardMaterial3D)bannerMesh.GetSurfaceMaterial(1)!;
        Assert.Equal("Red", red.ResourceName);
        Assert.True(red.DoubleSided);
        Assert.Equal(AlphaMode.Opaque, red.Transparency);
        // Linear 0.8 / 0.05 → sRGB 231 / 63.
        AssertColor(Color.FromArgb(255, 231, 63, 63), red.AlbedoColor);
        Assert.Equal("Glass", glass.ResourceName);
        Assert.Equal(AlphaMode.Blend, glass.Transparency);
        Assert.Equal(128, glass.AlbedoColor.A);
        Assert.Equal(6, bannerMesh.GetSurface(0).IndexCount);
        Assert.Equal(6, bannerMesh.GetSurface(1).IndexCount);

        Assert.False(world.Has<MeshInstance>(empty));
        AssertNear(new Vector3(2, 0, 0), world.Read<LocalTransform>(empty).Translation);
        scene.Release();
    }

    [Fact]
    public void InstancesShareResourcesAndTheImportIsCached()
    {
        var before = ModelImporter.ImportCount;
        using var world = new World();
        var scene = ResourceLoader.Load<EntityScene>(ModelPath);
        var (a, b) = (scene.Spawn(world)["Base"], scene.Spawn(world)["Base"]);
        Assert.NotEqual(a, b);
        Assert.Same(world.Read<MeshInstance>(a).Mesh.Value, world.Read<MeshInstance>(b).Mesh.Value);

        // Released and loaded again: the import cache answers, Assimp does not run again.
        scene.Release();
        Assert.False(ResourceLoader.IsCached(TestModel.ModelUid));
        var again = ResourceLoader.Load<EntityScene>(TestModel.ModelUid);
        Assert.Equal(before + 1, ModelImporter.ImportCount);
        Assert.True(ModelImporter.CacheCount >= 1);
        again.Release();

        // Changing the settings re-imports.
        var meta = Path.Combine(_project, ModelPath + ".mfmeta");
        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"scale\": 1", "\"scale\": 2", StringComparison.Ordinal));
        var scaled = ResourceLoader.Load<EntityScene>(ModelPath);
        Assert.Equal(new Vector3(2), world.Read<LocalTransform>(scaled.Spawn(world)["test_model"]).Scale);
        Assert.Equal(before + 2, ModelImporter.ImportCount);
        scaled.Release();
    }

    [Fact]
    public void ScenesInstanceModelsByUidAndSaveOnlyTheirOverrides()
    {
        using var world = new World();
        var model = ResourceLoader.Load<EntityScene>(ModelPath).Spawn(world);
        world.Get<LocalTransform>(model["test_model"]).Translation = new Vector3(4, 0, 0);
        world.Get<MeshInstance>(model["Base"]).CastsShadows = false;
        var ids = new Dictionary<string, Entity> { ["cart"] = model["test_model"] };
        var json = EntityScene.FromWorld(world, ids, scenes: [model]).ToJson();

        using var document = JsonDocument.Parse(json);
        var file = document.RootElement;
        var entry = Assert.Single(file.GetProperty("entities").EnumerateArray());
        var reference = file.GetProperty("resources").GetProperty(entry.GetProperty("scene").GetProperty("res").GetString()!);
        Assert.Equal(TestModel.ModelUid, reference.GetProperty("ref").GetString());
        Assert.Equal(ModelPath, reference.GetProperty("path").GetString());
        Assert.Equal(4, entry.GetProperty("components").GetProperty("LocalTransform").GetProperty("Translation")[0].GetSingle());
        Assert.False(entry.GetProperty("overrides").GetProperty("Base").GetProperty("MeshInstance").GetProperty("CastsShadows").GetBoolean());
        Assert.DoesNotContain("Positions", Encoding.UTF8.GetString(json), StringComparison.Ordinal); // no mesh data in the scene

        ResourceLoader.ClearCache();
        using var again = new World();
        var copy = EntityScene.Parse(json).Spawn(again);
        Assert.Equal(new Vector3(4, 0, 0), again.Read<LocalTransform>(copy["cart"]).Translation);
        Assert.False(again.Read<MeshInstance>(copy["cart/Base"]).CastsShadows);
        Assert.NotNull(again.Read<MeshInstance>(copy["cart/Banner"]).Mesh.Value);
    }

    [Fact]
    public void ModelImportSettingsReadAndWriteMeta()
    {
        var meta = new AssetMeta
        {
            Uid = "mdl_aaaaaaaaaaaa",
            Importer = ModelImportSettings.ImporterName,
            Settings = new ModelImportSettings { Scale = 0.01f, GenerateNormals = false, ImportMaterials = false, OptimizeMeshes = true }.ToMetaSettings(),
        };
        var settings = ModelImportSettings.FromMeta(meta);
        Assert.Equal(0.01f, settings.Scale);
        Assert.False(settings.GenerateNormals);
        Assert.False(settings.ImportMaterials);
        Assert.True(settings.OptimizeMeshes);

        var bad = new AssetMeta
        {
            Uid = "mdl_bbbbbbbbbbbb",
            Settings = new Dictionary<string, JsonElement> { ["scale"] = JsonElement.Parse("-3") },
        };
        Assert.Equal(1f, ModelImportSettings.FromMeta(bad).Scale);
        Assert.Equal(ModelImportSettings.Default, ModelImportSettings.FromMeta(null));
    }

    [Fact]
    public void MaterialsCanBeSkipped()
    {
        using var world = new World();
        var model = ModelImporter.ImportEntities(ModelPath, new ModelImportSettings { ImportMaterials = false }).Spawn(world);
        Assert.Null(world.Read<MeshInstance>(model["Base"]).Mesh.Value!.GetSurfaceMaterial(0));
    }

    [Fact]
    public void MissingAndBrokenModelsReportErrors()
    {
        Assert.Throws<FileNotFoundException>(() => ResourceLoader.Load<EntityScene>("Assets/Models/missing.gltf"));
        File.WriteAllText(Path.Combine(_project, "Assets", "Models", "broken.gltf"), "{ this is not gltf");
        Assert.Throws<InvalidDataException>(() => ResourceLoader.Load<EntityScene>("Assets/Models/broken.gltf"));
    }

    [Fact]
    public void TheCommittedTestModelMatchesTheGenerator()
    {
        // The tests (and the render tests) use the committed copy; it must be what the generator writes.
        // UPDATE_TEST_ASSETS=1 rewrites the committed copy from the generator.
        if (Environment.GetEnvironmentVariable("UPDATE_TEST_ASSETS") == "1")
            TestModel.Write(Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Models", "TestModel"));
        var committed = Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "TestModel");
        var generated = Path.Combine(_project, "Assets", "Models", "TestModel");
        foreach (var file in new[] { TestModel.GltfFile, TestModel.BinFile, TestModel.GltfFile + ".mfmeta", TestModel.TextureFile + ".mfmeta" })
            Assert.True(File.ReadAllBytes(Path.Combine(committed, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(generated, file))),
                $"{file} differs from the generator: run the generator (TestModel.Write) into Tests/Assets/Models/TestModel.");
        Assert.Equal(TestModel.Checker(8), Png.ReadRgba8(Path.Combine(committed, TestModel.TextureFile)).Pixels);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    private static void AssertColor(Color expected, Color actual)
    {
        Assert.InRange(actual.R, expected.R - 1, expected.R + 1);
        Assert.InRange(actual.G, expected.G - 1, expected.G + 1);
        Assert.InRange(actual.B, expected.B - 1, expected.B + 1);
        Assert.Equal(expected.A, actual.A);
    }
}
