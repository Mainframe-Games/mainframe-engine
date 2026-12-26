extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>Changing the recipe of a terrain in edit mode (docs/tools/edit-mode.md#terrain-recipes, issue #682).</summary>
[Collection(nameof(SerialResources))]
public sealed class RecipePreviewTests : IDisposable
{
    private const string Level = """
        {
          "format": 3,
          "uid": "scn_0000000000ab",
          "resources": { "Ground": { "path": "Assets/hills.terrain/terrain.mfres" } },
          "entities": [ { "id": "ground", "components": { "LocalTransform": {}, "Terrain": { "Data": { "res": "Ground" } } } } ]
        }
        """;

    private const string Height = "recipe.Steps.0.HeightMeters";

    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private readonly string _root = Directory.CreateTempSubdirectory("mf-recipe").FullName;
    private readonly string _source;
    private readonly SceneTree _tree = new();
    private readonly AssetHotReload _reload;
    private readonly EditMode _mode;

    public RecipePreviewTests()
    {
        _source = Path.Combine(_root, "project", "Assets");
        AssetDatabase.Current = new AssetDatabase(Path.Combine(_root, "project"));
        ResourceLoader.ClearCache();
        Directory.CreateDirectory(_source);
        File.WriteAllText(Path.Combine(_source, "level.mfscene"), Level);
        var recipe = new TerrainRecipe { SizeMeters = 256, Steps = [new HillShape { WidthMeters = 90f, HeightMeters = 20f }, new GullyErosion { WidthMeters = 40f }] };
        var data = TerrainGenerator.Create(recipe);
        data.SaveLayers(Path.Combine(_source, "hills.terrain"));
        ResourceSaver.Save(data, "Assets/hills.terrain/terrain.mfres");
        ResourceSaver.Save(recipe, "Assets/hills.mfres");
        foreach (var file in Directory.GetFiles(_source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(_root, "bin", "Assets", Path.GetRelativePath(_source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        AssetDatabase.Current = new AssetDatabase(Path.Combine(_root, "bin"));
        ResourceLoader.ClearCache();
        _reload = new AssetHotReload(_tree, [_source], watch: false);
        _tree.ChangeSceneToFile("Assets/level.mfscene");
        _reload.Update(0f);
        _mode = new EditMode(_tree);
        _mode.Select(Ground);
        Look();
    }

    public void Dispose()
    {
        _mode.Inspector.History.Clear();
        _mode.Dispose();
        _reload.Dispose();
        _tree.Shutdown();
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_root, recursive: true);
    }

    private Entity Ground => _tree.World.Resource<SceneEntities>()["ground"];

    private TerrainData Data => _tree.World.Read<MainframeEngine.Ecs.Terrain>(Ground).Data.Value!;

    private TerrainRecipe Recipe => _mode.Inspector.Recipes.Find(_tree.World, Ground)!.Recipe;

    private string Status => _mode.Inspector.Rows.Single(static row => row.Path == "recipe:state").Cells[0];

    private int IndexOf(string path) => _mode.Inspector.Rows.FindIndex(row => row.Path == path);

    private void Look()
    {
        _mode.Inspector.UpdateRecipes();
        _mode.Inspector.Update(Ground, 1f);
    }

    private void Await(Func<bool> done)
    {
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                Look();
                return done();
            },
            TimeSpan.FromSeconds(60)), Status);
    }

    private void Type(string path, string text)
    {
        _mode.Inspector.Press(IndexOf(path), 0, 0f);
        _mode.Inspector.Release();
        foreach (var letter in text)
            _mode.Inspector.Type(letter);
        _mode.Inspector.TypeKey(Key.Enter);
    }

    private void OpenStep()
    {
        _mode.Inspector.Open(IndexOf("recipe.Steps.0"));
        Look();
        Assert.Equal(["20"], _mode.Inspector.Rows[IndexOf(Height)].Cells[..1]);
    }

    [Fact]
    public void TheStepsOfTheRecipeAreListed()
    {
        Assert.Equal(["HillShape", "GullyErosion"], [_mode.Inspector.Rows[IndexOf("recipe.Steps.0")].Cells[0], _mode.Inspector.Rows[IndexOf("recipe.Steps.1")].Cells[0]]);
        Assert.Equal("as in its file", Status);
        OpenStep();
        Assert.False(_mode.IsBusy);
    }

    [Fact]
    public void ItIsRoughWhileASliderMovesThenCompleteAndUndoneIsAsItWas()
    {
        var before = Data;
        OpenStep();
        _mode.Inspector.Press(IndexOf(Height), 0, 0f);
        _mode.Inspector.Drag(60f, 1f);
        Await(() => !ReferenceEquals(Data, before));
        Assert.Equal(4f, Data.VertexSpacing);
        Look();
        Assert.True(_mode.Inspector.HasMouse); // the slider is still held

        _mode.Inspector.Release();
        Await(() => Data.VertexSpacing == 1f && !_mode.IsBusy);
        Assert.NotSame(before, Data);
        Assert.Equal(TerrainGenerator.Create(Recipe, TestContext.Current.CancellationToken).Heights.ToArray(), Data.Heights.ToArray());

        _mode.Inspector.Undo();
        Await(() => ReferenceEquals(Data, before));
        Assert.Equal("as in its file", Status);
        Assert.False(_mode.IsBusy);
    }

    [Fact]
    public void WhatIsKeptIsInTheFilesOnceItIsDone()
    {
        OpenStep();
        Type(Height, "35");
        _mode.KeepAll(); // before the terrain is done
        Await(() => !_mode.IsBusy);
        Assert.Equal("saved", Status);
        Assert.Contains("\"HeightMeters\": 35", File.ReadAllText(Path.Combine(_source, "hills.mfres")), StringComparison.Ordinal);
        var made = Data.Heights.ToArray();

        foreach (var root in new[] { "project", "bin" }) // the source, and what the game reads
        {
            AssetDatabase.Current = new AssetDatabase(Path.Combine(_root, root));
            ResourceLoader.ClearCache();
            var saved = ResourceLoader.Load<TerrainData>("Assets/hills.terrain/terrain.mfres");
            Assert.True(TerrainGenerator.IsUntouched(saved));
            Assert.Equal(TerrainGenerator.Create(ResourceLoader.Load<TerrainRecipe>("Assets/hills.mfres"), TestContext.Current.CancellationToken).GeneratedHash, saved.GeneratedHash);
            Assert.Equal(made.Max(), saved.Heights.ToArray().Max(), 0.01f);
        }
    }

    [Fact]
    public void AGameThatEndsFinishesWhatIsKept()
    {
        OpenStep();
        Type(Height, "35");
        _mode.KeepAll();
        _mode.Dispose();
        ResourceLoader.ClearCache();
        Assert.Equal(TerrainGenerator.Create(ResourceLoader.Load<TerrainRecipe>("Assets/hills.mfres"), TestContext.Current.CancellationToken).GeneratedHash, ResourceLoader.Load<TerrainData>("Assets/hills.terrain/terrain.mfres").GeneratedHash);
    }

    [Fact]
    public void WhatWasSculptedByHandIsNotLost()
    {
        var before = Data;
        before.SetHeightsFrom(static (x, z) => 5f);
        OpenStep();
        Type(Height, "35");
        Await(() => Status.StartsWith("not made", StringComparison.Ordinal));
        Assert.Same(before, Data);
        Assert.Contains("by hand", Status, StringComparison.Ordinal);
        Assert.False(_mode.IsBusy);
    }
}
