using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Navigation;

/// <summary>G3.3: <see cref="NavigationGridData"/>'s compact RLE strings, through a <c>.mfres</c>, and what is wrong in them.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class NavigationGridDataTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-nav-" + Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previous = AssetDatabase.Current;

    public NavigationGridDataTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder, "Levels"));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previous;
        Directory.Delete(_project, recursive: true);
    }

    private static AStarGrid2D RandomGrid(int seed, int width = 200, int height = 120)
    {
        var grid = GridMaps.Random(seed, width, height, 0.3, weights: true);
        grid.FillWeightScaleRegion(new Rect2I(10, 10, 40, 3), 2.5f);
        grid.SetPointWeightScale(new Vector2I(width - 1, height - 1), 0f);
        return grid;
    }

    private static void AssertSameCells(AStarGrid2D expected, AStarGrid2D actual)
    {
        Assert.Equal(expected.Region, actual.Region);
        for (var y = 0; y < expected.Region.Size.Y; y++)
        {
            for (var x = 0; x < expected.Region.Size.X; x++)
            {
                var c = new Vector2I(x, y);
                Assert.Equal(expected.IsPointSolid(c), actual.IsPointSolid(c));
                Assert.Equal(expected.GetPointWeightScale(c), actual.GetPointWeightScale(c));
            }
        }
    }

    [Fact]
    public void TheCodecRoundTripsSolidCellsAndWeights()
    {
        foreach (var seed in new[] { 1, 2, 3 })
        {
            var grid = RandomGrid(seed);
            var data = NavigationGridData.FromGrid(grid, NavigationGridSource.Physics);
            Assert.StartsWith("rle1:", data.Solid, StringComparison.Ordinal);
            Assert.StartsWith("rle1:", data.Weights, StringComparison.Ordinal);
            Assert.Equal(grid.SolidCount, data.SolidCount);
            var copy = new AStarGrid2D { Region = grid.Region };
            copy.Update();
            Assert.True(data.TryApply(copy, out var error), error);
            AssertSameCells(grid, copy);
        }

        // Edge cases: all walkable, all solid, the first cell solid.
        var empty = new AStarGrid2D { Region = new Rect2I(0, 0, 5, 5) };
        empty.Update();
        Assert.Equal("", NavigationGridData.FromGrid(empty).Solid);
        Assert.Equal("", NavigationGridData.FromGrid(empty).Weights);
        var full = new AStarGrid2D { Region = new Rect2I(0, 0, 5, 5) };
        full.Update();
        full.FillSolidRegion(full.Region);
        var fullCopy = new AStarGrid2D { Region = full.Region };
        fullCopy.Update();
        Assert.True(NavigationGridData.FromGrid(full).TryApply(fullCopy, out _));
        Assert.Equal(25, fullCopy.SolidCount);
    }

    [Fact]
    public void AResourceFileStaysCompactAndLoadsBack()
    {
        var grid = RandomGrid(9, 256, 256);
        var data = NavigationGridData.FromGrid(grid, NavigationGridSource.Physics);
        data.SourceHash = "0123456789abcdef";
        ResourceSaver.Save(data, "Assets/Levels/maze-nav.mfres");
        var text = File.ReadAllText(Path.Combine(_project, "Assets", "Levels", "maze-nav.mfres"));
        Assert.True(text.Split('\n').Length < 30, "a 256 × 256 grid is a handful of lines");
        Assert.Contains("\"type\": \"NavigationGridData\"", text, StringComparison.Ordinal);
        Assert.Contains("\"BakedFrom\": \"Physics\"", text, StringComparison.Ordinal);

        ResourceLoader.ClearCache();
        var loaded = ResourceLoader.Load<NavigationGridData>("Assets/Levels/maze-nav.mfres");
        Assert.Equal(grid.Region, loaded.Region);
        Assert.Equal("0123456789abcdef", loaded.SourceHash);
        var copy = new AStarGrid2D { Region = loaded.Region };
        copy.Update();
        Assert.True(loaded.TryApply(copy, out _));
        AssertSameCells(grid, copy);
        loaded.Release();
    }

    [Fact]
    public void CorruptOrMismatchedDataLeavesTheGridWalkableWithAWarning()
    {
        var sink = new MemoryLogSink { Levels = Log.Level.Warning };
        Log.AddSink(sink);
        try
        {
            using var h = new NavigationHarness(physics: false);
            var entity = h.Cells(4, 4, 32f, out var cells);
            h.Run(1);
            void Apply(NavigationGridData data)
            {
                h.World.Get<WalkableGrid2D>(entity).Cells = ResourceHandle.Of(data);
                h.Run(1);
                Assert.Equal(0, Assert.Single(h.Map.Grids).Grid.SolidCount);
            }

            Apply(new NavigationGridData { Region = cells.Region, Solid = "rle1:!!!not base64" });
            Apply(new NavigationGridData { Region = cells.Region, Solid = "rle1:" + Convert.ToBase64String([0, 200]) }); // runs past the region

            // Cells that were made for another region.
            var good = new AStarGrid2D { Region = new Rect2I(0, 0, 5, 5) };
            good.Update();
            good.SetPointSolid(Vector2I.One);
            var small = new AStarGrid2D { Region = new Rect2I(0, 0, 4, 4) };
            small.Update();
            Assert.False(NavigationGridData.FromGrid(good).TryApply(small, out var error));
            Assert.Contains("baked for region", error);
            Assert.Equal(0, small.SolidCount);
        }
        finally
        {
            Log.RemoveSink(sink);
        }

        var warnings = sink.Snapshot().Where(e => e.Message.Contains("has no walls", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Message.Contains("not valid rle1", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Message.Contains("run past the region", StringComparison.Ordinal));
    }
}
