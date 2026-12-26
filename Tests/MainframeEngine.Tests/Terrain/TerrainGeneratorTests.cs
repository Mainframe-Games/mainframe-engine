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

    // Water runs across the whole map, so those steps cannot make a tile.
    private static TerrainRecipe WithoutWater(string preset)
    {
        var recipe = Small(preset);
        recipe.Steps.RemoveAll(static step => step is ValleyErosion or HydraulicErosion or RiversAndLakes);
        recipe.Steps.Add(new ThermalErosion());
        return recipe;
    }

    // Recorded on Linux x64. CI runs this on macOS and Windows too, so a machine that rounds in another way shows here. When a change to the generator is meant to make other
    // land, raise TerrainGenerator.Version and record these again.
    [Theory]
    [InlineData("alps", "e59304b9dae1f2c2", "5a20956da9144fab")]
    [InlineData("hills", "ee2df15e590bba5c", "59a86a77dc02b2e8")]
    [InlineData("canyon", "c625e0f221439c0b", "463c7f8b18c9d16e")]
    [InlineData("dunes", "06bdd9ed2f882626", "b758cce73b571abd")]
    [InlineData("island", "f256707fa40f956d", "520f6cefce7b331d")]
    public void ARecipeGivesTheSameLandOnEveryMachine(string preset, string heights, string surfaces)
    {
        var data = TerrainGenerator.Create(Small(preset), out var report, Stop);
        Assert.Equal((heights, surfaces), (data.GeneratedHash, data.GeneratedSurfaceHash));
        if (preset is not "dunes" and not "island") // the wind makes hollows, and the bed of the sea may have some
            Assert.Equal(0, report.Pits);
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
        var recipe = WithoutWater(preset);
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
        var recipe = Small("hills");
        var path = Path.Combine(_project, AssetDatabase.ContentFolder, "hills.mfres");
        ResourceSaver.Save(recipe, path);
        var folder = Path.Combine(_project, AssetDatabase.ContentFolder, "hills.terrain");
        var data = TerrainGenerator.Create(recipe, Stop);
        data.SaveLayers(folder);
        ResourceSaver.Save(data, Path.Combine(folder, TerrainData.ResourceFileName));
        ResourceLoader.ClearCache();

        var loaded = ResourceLoader.Load<TerrainRecipe>(path);
        Assert.Equal(recipe.Steps.Select(static s => s.GetType()), loaded.Steps.Select(static s => s.GetType()));
        Assert.Equal(data.GeneratedHash, TerrainGenerator.Create(loaded, Stop).GeneratedHash);
        var terrain = ResourceLoader.Load<TerrainData>(Path.Combine(folder, TerrainData.ResourceFileName));
        Assert.True(TerrainGenerator.IsUntouched(terrain));
        Assert.Equal(data.Rivers.Select(static river => river.GetBakedLength()), terrain.Rivers.Select(static river => river.GetBakedLength()));
        Assert.Equal(data.MaxWaterDepth, terrain.MaxWaterDepth);
    }

    [Fact]
    public void AStepThatIsOffDoesNothingAndTheOthersKeepTheirShape()
    {
        var recipe = Small("hills");
        var hills = new TerrainRecipe { SizeMeters = 1024, VertexSpacing = 4f, Steps = [recipe.Steps[0]] };
        var alone = TerrainGenerator.Create(hills, Stop);
        recipe.Steps.RemoveRange(2, recipe.Steps.Count - 2);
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
    public void APlaceIsLevelAndMeetsTheLandAroundIt()
    {
        var recipe = new TerrainRecipe { Steps = [new Plane(), new LevelGround { Center = new Vector2(90f, 64f), RadiusMeters = 10f, FadeMeters = 20f, HeightMeters = 7f }] };
        var heights = TerrainGenerator.Heights(recipe, 129, 1f, Vector2.Zero, null, Stop);
        Assert.Equal([7f, 7f, Plane.At(121), Plane.At(59)], [heights[64 * 129 + 90], heights[70 * 129 + 84], heights[64 * 129 + 121], heights[64 * 129 + 59]]);
        Assert.InRange(heights[64 * 129 + 110], MathF.Min(7f, Plane.At(110)), MathF.Max(7f, Plane.At(110)));
    }

    [Fact]
    public void AShoreIsGentlerThanTheLandBehindIt()
    {
        var sea = Plane.At(100);
        var recipe = new TerrainRecipe { Steps = [new Plane(), new ShoreShape { SeaMeters = sea, ReachMeters = 4f, Flatness = 0.5f }] };
        var heights = TerrainGenerator.Heights(recipe, 129, 1f, Vector2.Zero, null, Stop);
        Assert.Equal(sea, heights[100], 3);
        Assert.InRange((heights[101] - heights[100]) / (Plane.At(101) - sea), 0.45f, 0.7f);
        Assert.Equal(Plane.At(128), heights[128], 3);
        for (var x = 1; x < 129; x++)
            Assert.True(heights[x] >= heights[x - 1], $"the ground falls at {x}");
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

    [Fact]
    public void AnIslandDrainsToTheSea()
    {
        const int side = 257;
        var heights = TerrainGenerator.Heights(Small("island"), side, 4f, Vector2.Zero, null, Stop);
        var drainage = new TerrainDrainage(side);
        drainage.Flood(heights, 0f, Stop);
        for (var i = 0; i < heights.Length; i++)
            Assert.Equal(heights[i], drainage.Filled[i], 0.01f);
    }

    [Fact]
    public void WaterFindsTheWayOutOfAHollow()
    {
        // A bowl with a rim of 10 that is 6 high in one place.
        const int side = 9;
        var heights = new float[side * side];
        for (var i = 0; i < heights.Length; i++)
            heights[i] = Math.Max(Math.Abs(i % side - 4), Math.Abs(i / side - 4)) switch { 4 => 1f, 3 => 10f, _ => 2f };
        heights[4 * side + 7] = 6f;
        var drainage = new TerrainDrainage(side);
        drainage.Flood(heights, -1f, Stop);
        Assert.InRange(drainage.Filled[4 * side + 4], 6f, 6.01f);
        Assert.Equal(26f, drainage.Area[4 * side + 7]); // the 25 points of the bowl, and itself
        var places = new int[heights.Length];
        for (var n = 0; n < places.Length; n++)
            places[drainage.Order[n]] = n;
        for (var i = 0; i < places.Length; i++)
            Assert.True(drainage.Receiver[i] == i || places[drainage.Receiver[i]] < places[i]);
        drainage.Breach(heights);
        Assert.Equal(2f, heights[4 * side + 7]);
    }

    [Fact]
    public void LooseGroundSlidesAndNothingIsLost()
    {
        const int side = 65;
        var recipe = new TerrainRecipe { Steps = [new Tower()] };
        var before = TerrainGenerator.Heights(recipe, side, 1f, Vector2.Zero, null, Stop);
        recipe.Steps.Add(new ThermalErosion { Rounds = 64, Strength = 1f });
        var after = TerrainGenerator.Heights(recipe, side, 1f, Vector2.Zero, null, Stop);
        Assert.True(after.Max() < before.Max() * 0.7f, $"{after.Max()} m of {before.Max()} m are left");
        Assert.Equal(before.Sum(), after.Sum(), 1f);
    }

    [Fact]
    public void RiversGrowOnTheirWayDown()
    {
        var recipe = Small("hills");
        var most = 0f;
        recipe.Steps.Add(new Reads(field =>
        {
            foreach (var flow in field.Flow)
                most = Math.Max(most, flow);
            Assert.Contains(field.Deposit, static soil => soil > 1f);
        }));
        TerrainGenerator.Heights(recipe, 257, 4f, Vector2.Zero, null, Stop);
        Assert.InRange(most, 0.1f * 1024 * 1024, 1.1f * 1024 * 1024); // the largest river has a tenth of the map or more
    }

    [Theory]
    [InlineData("alps")]
    [InlineData("hills")]
    [InlineData("island")]
    public void RiversNeverRunUphillAndEndInWaterOrAtTheEdge(string preset)
    {
        var data = TerrainGenerator.Create(Small(preset), Stop);
        Assert.NotEmpty(data.Rivers);
        var ends = new List<Vector3>();
        foreach (var river in data.Rivers)
        {
            var last = float.PositiveInfinity;
            foreach (var point in river.GetBakedPoints())
            {
                Assert.True(point.Y <= last + 0.002f, $"{point} is above {last}");
                last = point.Y;
            }

            ends.Add(river.GetPointPosition(river.PointCount - 1));
        }

        for (var i = 0; i < ends.Count; i++)
        {
            var end = ends[i];
            var (x, z) = ((int)MathF.Round(end.X / 4f), (int)MathF.Round(end.Z / 4f));
            var atEdge = x <= 1 || z <= 1 || x >= data.VerticesPerSide - 2 || z >= data.VerticesPerSide - 2;
            var inLake = data.GetWaterFraction(x, z) > 0f;
            var inSea = preset == "island" && end.Y <= 0f;
            var inRiver = data.Rivers.Where((_, other) => other != i).Any(river => Vector3.Distance(river.GetClosestPoint(end), end) < 12f);
            Assert.True(atEdge || inLake || inSea || inRiver, $"river {i} of {preset} ends at {end}");
        }
    }

    [Fact]
    public void ALakeIsWhereTheGameWantsIt()
    {
        var recipe = Small("alps");
        var waters = recipe.Steps.OfType<RiversAndLakes>().Single();
        waters.Lakes = 0;
        var river = TerrainGenerator.Create(recipe, Stop).Rivers.MaxBy(static it => it.GetBakedLength())!;
        var place = river.SampleBaked(river.GetBakedLength() * 0.6f);
        waters.LakesAt = [new Vector3(place.X, 14f, place.Z)];
        var data = TerrainGenerator.Create(recipe, Stop);

        var (wet, nearest) = (0, float.MaxValue);
        for (var z = 0; z < data.VerticesPerSide; z++)
        {
            for (var x = 0; x < data.VerticesPerSide; x++)
            {
                if (data.GetWaterFraction(x, z) == 0f)
                    continue;
                wet++;
                nearest = MathF.Min(nearest, Vector2.Distance(new Vector2(x, z) * data.VertexSpacing, new Vector2(place.X, place.Z)));
            }
        }

        Assert.True(wet > 50, $"{wet} wet vertices");
        Assert.InRange(nearest, 0f, RiversAndLakes.PlaceMeters);
    }

    [Theory]
    [InlineData("alps")]
    [InlineData("hills")]
    public void ALakeIsLevelAndHasAShore(string preset)
    {
        var data = TerrainGenerator.Create(Small(preset), Stop);
        var side = data.VerticesPerSide;
        var (level, wet, leaks) = (float.NaN, 0, 0);
        for (var z = 1; z < side - 1; z++)
        {
            for (var x = 1; x < side - 1; x++)
            {
                if (data.GetWaterFraction(x, z) == 0f)
                    continue;
                wet++;
                var here = data.Heights[z * side + x];
                level = float.IsNaN(level) ? here : level;
                Assert.Equal(level, here, 0.1f);
                foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (data.GetWaterFraction(x + dx, z + dz) == 0f && data.Heights[(z + dz) * side + x + dx] < here - 0.1f)
                        leaks++;
            }
        }

        Assert.True(wet > 50, $"{wet} points of water");
        Assert.True(leaks <= 12, $"{leaks} points beside the lake are below it"); // the channel of the river that leaves it
    }

    [Fact]
    public void GroundCanFollowTheWaterAndTheSoil()
    {
        var recipe = Small("hills");
        recipe.Surfaces = [new() { Layer = 0 }, new() { Layer = 1, Deposit = new Vector2(1f, 2f), Ragged = 0f }, new() { Layer = 3, Flow = new Vector2(30_000f, 60_000f), Ragged = 0f }];
        var data = TerrainGenerator.Create(recipe, Stop);
        var (soil, beds) = (0f, 0f);
        for (var z = 0; z < data.CellsPerSide; z++)
            for (var x = 0; x < data.CellsPerSide; x++)
                (soil, beds) = (soil + data.GetLayerWeight(1, x, z), beds + data.GetLayerWeight(3, x, z));
        var cells = (float)(data.CellsPerSide * data.CellsPerSide);
        Assert.InRange(soil / cells, 0.01f, 0.6f);
        Assert.InRange(beds / cells, 0.005f, 0.2f);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void SurfacesAreTheSameInTilesAndWithOneThread(string preset)
    {
        var recipe = WithoutWater(preset);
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

    [Fact]
    public void TheBanksOfARiverAreGreenAndWetAndCrestsArePale()
    {
        var recipe = Small("hills");
        recipe.Ground = new GroundLook { Patches = 0f };
        var data = TerrainGenerator.Create(recipe, Stop);
        var all = new Rect2I(0, 0, data.CellsPerSide, data.CellsPerSide);
        var texels = new uint[all.Area];
        data.GetCells(TerrainLayers.Ground, 0, all, texels);
        var (soaked, points) = (0, 0);
        foreach (var river in data.Rivers)
        {
            for (var i = 0; i < river.PointCount; i++, points++)
            {
                var at = river.GetPointPosition(i) / data.CellSize;
                var look = texels[Math.Min((int)at.Z, data.CellsPerSide - 1) * data.CellsPerSide + Math.Min((int)at.X, data.CellsPerSide - 1)];
                soaked += look >> 24 > 128 && (look & 255) < 100 ? 1 : 0;
            }
        }

        Assert.True(points > 10 && soaked > points * 0.8f, $"{soaked} of {points} points of the rivers are wet and dark");
        Assert.InRange(texels.Count(static look => look >> 24 > 128) / (float)all.Area, 0.003f, 0.25f); // the banks: under water nothing shines
        Assert.InRange(texels.Count(static look => (look & 255) > 150) / (float)all.Area, 0.02f, 0.5f); // worn: more red
    }

    [Fact]
    public void ALandWithoutALookKeepsPlainGround()
    {
        var recipe = Small("hills");
        recipe.Steps.RemoveRange(1, recipe.Steps.Count - 1);
        var data = TerrainGenerator.Create(recipe, Stop);
        Assert.True(data.HasGroundMap);
        recipe.Ground = null;
        var plain = TerrainGenerator.Create(recipe, Stop);
        Assert.False(plain.HasGroundMap);
        TerrainGenerator.Generate(recipe, data, default, Stop); // takes the look off again
        Assert.Equal(plain.GeneratedSurfaceHash, data.GeneratedSurfaceHash);
        Assert.True(TerrainGenerator.IsSurfaceUntouched(data));
        data.SetCells(TerrainLayers.Ground, 0, new Rect2I(3, 3, 1, 1), [0xFF808080u]);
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

    private sealed class Tower : TerrainShape
    {
        protected override float HeightAt(float x, float z, uint seed) => x is >= 28f and <= 36f && z is >= 28f and <= 36f ? 30f : 0f;
    }

    private sealed class Reads(Action<TerrainField> look) : TerrainStep
    {
        protected internal override void Apply(TerrainField field) => look(field);
    }

    private sealed class CancelsStep(CancellationTokenSource source) : TerrainStep
    {
        protected internal override void Apply(TerrainField field) => source.Cancel();
    }
}
