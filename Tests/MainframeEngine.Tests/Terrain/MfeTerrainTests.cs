using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Terrain;

/// <summary><c>mfe terrain</c>: a recipe, the terrain from it and a picture of it (docs/worlds/terrain-generation.md#mfe-terrain).</summary>
[Collection(nameof(SerialResources))] // process-wide asset database and loader cache
public sealed class MfeTerrainTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("mf-mfe-terrain").FullName;
    private StringWriter _output = new();
    private StringWriter _error = new();

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        Directory.Delete(_scratch, recursive: true);
    }

    private string Recipe => Path.Combine(_scratch, "hills.mfres");

    private string Terrain => Path.Combine(_scratch, "hills.terrain", TerrainData.ResourceFileName);

    private int Run(params string[] args)
    {
        (_output, _error) = (new StringWriter(), new StringWriter());
        ResourceLoader.ClearCache(); // each command is a process of its own
        return MfeCli.Run(["terrain", .. args], _output, _error);
    }

    private void NewHills() => Assert.Equal(0, Run("new", Recipe, "--preset", "hills", "--size", "512", "--spacing", "4", "--seed", "3"));

    [Fact]
    public void ARecipeBecomesATerrainAndAgainTheSameOne()
    {
        NewHills();
        Assert.Equal(0, Run("generate", Recipe, "--json"));
        using var first = JsonDocument.Parse(_output.ToString());
        Assert.Equal(Terrain, first.RootElement.GetProperty("path").GetString());
        Assert.Equal(0, first.RootElement.GetProperty("cutOff").GetInt32());
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Terrain)!, TerrainData.HeightmapFile)));

        Assert.Equal(0, Run("generate", Recipe, "--json"));
        using var second = JsonDocument.Parse(_output.ToString());
        Assert.Equal(first.RootElement.GetProperty("hash").GetString(), second.RootElement.GetProperty("hash").GetString());
    }

    [Fact]
    public void AboveOneTerrainItIsALandOfTiles()
    {
        var path = Path.Combine(_scratch, "wide.mfres");
        Assert.Equal(0, Run("new", path, "--preset", "dunes", "--size", "4096", "--spacing", "2"));
        Assert.Contains("16 × 16 tiles", _output.ToString(), StringComparison.Ordinal);
        Assert.False(ResourceLoader.Load<TerrainWorld>(path).HasMap);

        Assert.Equal(0, Run("generate", path));
        ResourceLoader.ClearCache();
        var land = ResourceLoader.Load<TerrainWorld>(path);
        Assert.True(land.HasMap);
        Assert.False(land.IsMapOutdated);
        Assert.True(land.HeightMax > land.HeightMin);
    }

    [Fact]
    public void PaintIsNotReplacedWithoutForce()
    {
        NewHills();
        Assert.Equal(0, Run("generate", Recipe));
        var data = ResourceLoader.Load<TerrainData>(Terrain);
        Assert.True(TerrainGenerator.IsSurfaceUntouched(data));
        data.PaintSurface(new System.Numerics.Vector2(200f, 200f), 60f, 3);
        data.SaveLayers();

        Assert.Equal(2, Run("generate", Recipe));
        Assert.Contains("painted", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, Run("generate", Recipe, "--force"));
        ResourceLoader.ClearCache();
        Assert.True(TerrainGenerator.IsSurfaceUntouched(ResourceLoader.Load<TerrainData>(Terrain)));
    }

    [Fact]
    public void SculptedLandIsNotReplacedWithoutForceAndPaintStaysWithoutSurfaces()
    {
        NewHills();
        var recipe = ResourceLoader.Load<TerrainRecipe>(Recipe);
        recipe.Surfaces.Clear();
        ResourceSaver.Save(recipe, Recipe);
        Assert.Equal(0, Run("generate", Recipe));
        var data = ResourceLoader.Load<TerrainData>(Terrain);
        data.SetHeights(new Rect2I(5, 5, 1, 1), [100f]);
        data.PaintSurface(new System.Numerics.Vector2(200f, 200f), 60f, 3);
        data.SaveLayers();
        var heightmap = Path.Combine(Path.GetDirectoryName(Terrain)!, TerrainData.HeightmapFile);
        var sculpted = File.ReadAllBytes(heightmap);

        Assert.Equal(2, Run("generate", Recipe));
        Assert.Contains("--force", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(sculpted, File.ReadAllBytes(heightmap));

        Assert.Equal(0, Run("generate", Recipe, "--force", "--seed", "4"));
        Assert.NotEqual(sculpted, File.ReadAllBytes(heightmap));
        ResourceLoader.ClearCache();
        data = ResourceLoader.Load<TerrainData>(Terrain);
        Assert.True(TerrainGenerator.IsUntouched(data));
        Assert.True(data.GetLayerWeight(3, 50, 50) > 0.9f, "the paint is gone");
    }

    [Fact]
    public void ARecipeThatIsThereStays()
    {
        NewHills();
        var before = File.ReadAllBytes(Recipe);
        Assert.Equal(2, Run("new", Recipe, "--preset", "alps"));
        Assert.Equal(before, File.ReadAllBytes(Recipe));
        Assert.Equal(0, Run("new", Recipe, "--preset", "alps", "--force"));
        Assert.NotEqual(before, File.ReadAllBytes(Recipe));
    }

    [Fact]
    public void TheMapsNeedNoGpu()
    {
        NewHills();
        var picture = Path.Combine(_scratch, "hills.png");
        Assert.Equal(0, Run("render", Recipe, "-o", picture, "--views", "above,ridges", "--width", "320", "--json"));
        using var json = JsonDocument.Parse(_output.ToString());
        Assert.Equal(["above", "ridges"], json.RootElement.GetProperty("views").EnumerateArray().Select(static v => v.GetString()));
        Assert.True(File.Exists(picture));

        Assert.Equal(0, Run("generate", Recipe));
        Assert.Equal(0, Run("render", Terrain, "-o", picture, "--views", "above", "--width", "160"));
    }

    [Theory]
    [InlineData("new", "x.mfres", "--preset", "moon")]
    [InlineData("new", "x.png", "--preset", "alps")]
    [InlineData("new", "x.mfres", "--preset", "alps", "--size", "1001")]
    [InlineData("generate", "missing.mfres")]
    [InlineData("render", "alps", "-o", "x.png", "--views", "below")]
    [InlineData("render", "alps", "--views", "above")]
    [InlineData("grow")]
    public void WrongInputWritesNothing(params string[] args)
    {
        Assert.Equal(2, Run([.. args, "--project", _scratch]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_scratch));
        Assert.NotEmpty(_error.ToString());
    }
}
