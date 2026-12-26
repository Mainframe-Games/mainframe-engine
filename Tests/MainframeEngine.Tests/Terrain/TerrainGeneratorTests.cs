using System.Numerics;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Terrain;

/// <summary>Landscapes from a recipe (docs/worlds/terrain-generation.md).</summary>
[Collection(nameof(SerialResources))] // process-wide asset database and loader cache
public sealed class TerrainGeneratorTests : IDisposable
{
    private readonly string _project = Directory.CreateTempSubdirectory("mf-terrain-generator").FullName;
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public TerrainGeneratorTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_project, recursive: true);
    }

    public static TheoryData<string> Presets => [.. TerrainPresets.Names];

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static TerrainRecipe Small(string preset)
    {
        var recipe = TerrainPresets.Create(preset);
        (recipe.SizeMeters, recipe.VertexSpacing) = (1024, 4f);
        return recipe;
    }

    // Recorded on Linux x64. CI runs this on macOS and Windows too, so a machine that rounds in another way shows here. When a change to the generator is meant to make other
    // land, raise TerrainGenerator.Version and record these again.
    [Theory]
    [InlineData("alps", "1cc1c0b11bc62b34", "2b6fc12924aaa142")]
    [InlineData("hills", "b67326ea50c25909", "dcb4d636eda60e61")]
    [InlineData("canyon", "1ec51d82468909e4", "dcea0b395c0f5625")]
    [InlineData("dunes", "06bdd9ed2f882626", "5776030b374a2325")]
    [InlineData("island", "289037f717b1589c", "d885d132def2f69a")]
    public void ARecipeGivesTheSameLandOnEveryMachine(string preset, string heights, string surfaces)
    {
        var data = TerrainGenerator.Create(Small(preset), Stop);
        Assert.Equal((heights, surfaces), (data.GeneratedHash, data.GeneratedSurfaceHash));
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TheWorkersMakeWhatOneThreadMakes(string preset)
    {
        var recipe = Small(preset);
        var workers = TerrainGenerator.Heights(recipe, 129, 4f, Vector2.Zero, null, Stop);
        var alone = TerrainGenerator.Heights(recipe, 129, 4f, Vector2.Zero, null, Stop, oneThread: true);
        Assert.Equal(alone, workers);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TilesSideBySideHaveTheSameEdge(string preset)
    {
        var recipe = Small(preset);
        const int side = 65;
        const float size = 64 * 4f;
        var here = TerrainGenerator.Heights(recipe, side, 4f, new Vector2(size, size), null, Stop);
        var east = TerrainGenerator.Heights(recipe, side, 4f, new Vector2(2 * size, size), null, Stop);
        var south = TerrainGenerator.Heights(recipe, side, 4f, new Vector2(size, 2 * size), null, Stop);
        for (var i = 0; i < side; i++)
        {
            Assert.Equal(here[i * side + side - 1], east[i * side]);
            Assert.Equal(here[(side - 1) * side + i], south[i]);
        }
    }

    [Fact]
    public void AnotherSeedMakesOtherLand()
    {
        var recipe = Small("hills");
        var first = TerrainGenerator.Create(recipe, Stop).GeneratedHash;
        recipe.Seed++;
        Assert.NotEqual(first, TerrainGenerator.Create(recipe, Stop).GeneratedHash);
    }

    [Fact]
    public void TheRangeFitsTheLandOrTheReportSaysWhatWasCutOff()
    {
        var recipe = Small("alps");
        var data = TerrainGenerator.Create(recipe, out var report, Stop);
        Assert.Equal(0, report.CutOff);
        Assert.InRange(report.Lowest, data.HeightMin, data.HeightMax);
        Assert.InRange(report.Highest, 300f, data.HeightMax);

        var low = new TerrainData { SizeMeters = 1024, VertexSpacing = 4f, ChunkMeters = 256, HeightMin = 0f, HeightMax = 100f };
        report = TerrainGenerator.Generate(recipe, low, default, Stop);
        Assert.True(report.CutOff > 1000, $"{report.CutOff} points cut off");
        Assert.True(report.Highest > 300f, "the report has the height from before the cut");
    }

    [Fact]
    public void SculptedLandIsNoLongerUntouched()
    {
        var data = TerrainGenerator.Create(Small("hills"), Stop);
        Assert.True(TerrainGenerator.IsUntouched(data));
        data.SetHeights(new Rect2I(10, 10, 1, 1), [150f]);
        Assert.False(TerrainGenerator.IsUntouched(data));
        Assert.False(TerrainGenerator.IsUntouched(TerrainData.Create(TerrainProfile.Realistic, 64, 1f)));
    }

    [Fact]
    public void ACancelledGenerationLeavesTheTerrainAsItWas()
    {
        var data = TerrainGenerator.Create(Small("hills"), Stop);
        var before = data.Heights.ToArray();
        using var cancel = new CancellationTokenSource();
        var recipe = Small("alps");
        recipe.Steps.Insert(1, new CancelsStep(cancel));
        Assert.Throws<OperationCanceledException>(() => TerrainGenerator.Generate(recipe, data, default, cancel.Token));
        Assert.Equal(before, data.Heights.ToArray());
        Assert.True(TerrainGenerator.IsUntouched(data));
    }

    [Fact]
    public void ARecipeAndItsTerrainAreTheSameAfterSavingAndLoading()
    {
        var recipe = Small("canyon");
        var path = Path.Combine(_project, AssetDatabase.ContentFolder, "canyon.mfres");
        ResourceSaver.Save(recipe, path);
        var folder = Path.Combine(_project, AssetDatabase.ContentFolder, "canyon.terrain");
        var data = TerrainGenerator.Create(recipe, Stop);
        data.SaveLayers(folder);
        ResourceSaver.Save(data, Path.Combine(folder, TerrainData.ResourceFileName));
        ResourceLoader.ClearCache();

        var loaded = ResourceLoader.Load<TerrainRecipe>(path);
        Assert.Equal(recipe.Steps.Select(static s => s.GetType()), loaded.Steps.Select(static s => s.GetType()));
        Assert.Equal(data.GeneratedHash, TerrainGenerator.Create(loaded, Stop).GeneratedHash);
        Assert.True(TerrainGenerator.IsUntouched(ResourceLoader.Load<TerrainData>(Path.Combine(folder, TerrainData.ResourceFileName))));
    }

    [Fact]
    public void AStepThatIsOffDoesNothingAndTheOthersKeepTheirShape()
    {
        var recipe = Small("hills");
        var hills = new TerrainRecipe { SizeMeters = 1024, VertexSpacing = 4f, Steps = [recipe.Steps[0]] };
        var alone = TerrainGenerator.Create(hills, Stop);
        recipe.Steps[1].Enabled = false;
        Assert.Equal(alone.Heights.ToArray(), TerrainGenerator.Create(recipe, Stop).Heights.ToArray());
        (recipe.Steps[1].Enabled, recipe.Steps[1].Amount) = (true, 0f);
        Assert.Equal(alone.Heights.ToArray(), TerrainGenerator.Create(recipe, Stop).Heights.ToArray());
    }

    [Fact]
    public void AStepInPatchesLeavesLandBetweenThem()
    {
        var hills = new TerrainRecipe { SizeMeters = 1024, VertexSpacing = 4f, Steps = [new HillShape()] };
        var plain = TerrainGenerator.Heights(hills, 257, 4f, Vector2.Zero, null, Stop);
        hills.Steps.Add(new Terraces { TiltMeters = 0f, PatchMeters = 200f });
        var patched = TerrainGenerator.Heights(hills, 257, 4f, Vector2.Zero, null, Stop);
        var same = 0;
        for (var i = 0; i < plain.Length; i++)
            if (plain[i] == patched[i])
                same++;
        Assert.InRange(same / (float)plain.Length, 0.15f, 0.85f);
    }

    [Fact]
    public void AHeightmapIsAShape()
    {
        const int side = 33;
        var pixels = new ushort[side * side];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (ushort)(i % side * 65535 / (side - 1)); // a slope up to the east
        Png.WriteGray16(Path.Combine(_project, AssetDatabase.ContentFolder, "slope.png"), side, side, pixels);
        var recipe = new TerrainRecipe
        {
            SizeMeters = 64,
            VertexSpacing = 1f,
            Steps = [new HeightmapShape { File = "Assets/slope.png", SizeMeters = 64f, HeightMeters = 32f }],
        };
        var heights = TerrainGenerator.Heights(recipe, 65, 1f, Vector2.Zero, null, Stop);
        Assert.Equal(0f, heights[0], 2);
        Assert.Equal(16f, heights[20 * 65 + 32], 2);
        Assert.Equal(32f, heights[64], 2);
    }

    [Fact]
    public void GulliesCutSlopesAndLeaveFlatGroundAlone()
    {
        var steps = new TerrainRecipe { Steps = [new Plane(), new GullyErosion()] };
        var ridges = new float[129 * 129];
        var heights = TerrainGenerator.Heights(steps, 129, 1f, Vector2.Zero, ridges, Stop);
        var (flat, slope) = (0f, 0f);
        for (var z = 0; z < 129; z++)
        {
            for (var x = 0; x < 129; x++)
            {
                var off = MathF.Abs(heights[z * 129 + x] - Plane.At(x));
                if (x < 60)
                    flat = Math.Max(flat, off);
                else if (x > 70)
                    slope = Math.Max(slope, off);
            }
        }

        Assert.Equal(0f, flat);
        Assert.InRange(slope, 2f, 40f);
        Assert.All(ridges, static r => Assert.InRange(r, -1f, 1f));
        Assert.Contains(ridges, static r => r > 0.5f);
        Assert.Contains(ridges, static r => r < -0.3f);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void SurfacesAreTheSameInTilesAndWithOneThread(string preset)
    {
        var recipe = Small(preset);
        const int side = 129, half = 65;
        var whole = TerrainGenerator.Surfaces(recipe, side, 4f, new Vector2(256f, 256f), Stop);
        var east = TerrainGenerator.Surfaces(recipe, half, 4f, new Vector2(256f + 64 * 4f, 256f), Stop, oneThread: true);
        Assert.Equal(whole.Length, east.Length);
        for (var image = 0; image < whole.Length; image++)
            for (var row = 0; row < 64; row++)
                Assert.Equal(whole[image].AsSpan(row * 128 + 64, 64).ToArray(), east[image].AsSpan(row * 64, 64).ToArray());
    }

    [Fact]
    public void GroundFitsTheShapeOfTheLand()
    {
        var recipe = TerrainPresets.Create("alps");
        recipe.SizeMeters = 512;
        recipe.Steps.Clear();
        recipe.Steps.Add(new Cliff());
        var data = TerrainGenerator.Create(recipe, Stop);
        Assert.True(data.GetLayerWeight(0, 50, 250) + data.GetLayerWeight(1, 50, 250) > 0.95f, "grass or earth on the meadow");
        Assert.True(data.GetLayerWeight(2, 215, 250) > 0.95f, "rock on the cliff");
        Assert.True(Mean(data, 3, 185) > 0.4f, $"scree below the cliff: {Mean(data, 3, 185)}");
        Assert.True(Mean(data, 3, 130) < 0.05f, "no scree far from it");
        Assert.True(Mean(data, 4, 400) > 0.8f, $"snow on the plateau: {Mean(data, 4, 400)}");
        Assert.True(TerrainGenerator.IsSurfaceUntouched(data));
        data.PaintSurface(new Vector2(50f, 50f), 5f, 2);
        Assert.False(TerrainGenerator.IsSurfaceUntouched(data));
        Assert.True(TerrainGenerator.IsUntouched(data));
    }

    [Fact]
    public void WithoutSurfacesThePaintStays()
    {
        var recipe = Small("hills");
        recipe.Surfaces.Clear();
        var data = TerrainGenerator.Create(recipe, Stop);
        Assert.True(TerrainGenerator.IsSurfaceUntouched(data));
        data.PaintSurface(new Vector2(500f, 500f), 50f, 7);
        TerrainGenerator.Generate(recipe, data, default, Stop);
        Assert.Equal(1f, data.GetLayerWeight(7, 125, 125));
        Assert.False(TerrainGenerator.IsSurfaceUntouched(data));
    }

    private static float Mean(TerrainData data, int layer, int column)
    {
        var sum = 0f;
        for (var row = 100; row < 400; row++)
            sum += data.GetLayerWeight(layer, column, row);
        return sum / 300f;
    }

    // A meadow, a slope of 28 degrees up to a cliff, and a plateau at 500 m.
    private sealed class Cliff : TerrainShape
    {
        protected override float HeightAt(float x, float z, uint seed) =>
            x < 160f ? 0f : x < 200f ? (x - 160f) * 0.53f : x < 240f ? 21.2f + (x - 200f) * 11.97f : 500f;
    }

    private sealed class Plane : TerrainShape
    {
        public static float At(float x) => Math.Max(x - 64f, 0f);

        protected override float HeightAt(float x, float z, uint seed) => At(x);
    }

    private sealed class CancelsStep(CancellationTokenSource source) : TerrainStep
    {
        protected internal override void Apply(TerrainField field) => source.Cancel();
    }
}
