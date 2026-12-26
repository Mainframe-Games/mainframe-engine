namespace MainframeEngine.RenderTests;

/// <summary>
/// The Realistic terrain: chunk meshes with LOD levels and skirts, lit and shadowed by the sun; and its splat material
/// (ADR 0156: four generated layers, height blending, a triplanar cliff, near and far bands).
/// </summary>
public class TerrainRenderTests
{
    private static string Output(string scene) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, scene);

    [Fact]
    public void TerrainRendersCleanlyAndMatchesGolden()
    {
        var result = HostRunner.Run("terrain", Output("terrain"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void TerrainFramesAllocateNothingWhileTheCameraOrbits()
    {
        // The orbit loops every 120 frames: every chunk's LOD switches happen during the warm-up and again measured.
        const int warmup = 150, measured = 240;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "terrain", Output("terrain-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Terrain frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void FacetedTerrainRendersCleanlyAndMatchesGolden()
    {
        // G8a.4: palette facets, a path, sand, rock, banded lawn with a cut-grass tint, a box's shadow on the facets.
        var result = HostRunner.Run("terrain-faceted", Output("terrain-faceted"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void FacetedTerrainFramesAllocateNothingWhilePaintedAndOrbited()
    {
        const int warmup = 150, measured = 240;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "terrain-faceted", Output("terrain-faceted-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Faceted terrain frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TerrainSplatMaterialRendersCleanlyAndMatchesGolden()
    {
        var result = HostRunner.Run("terrain-splat", Output("terrain-splat"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Theory]
    [InlineData(10)] // from the air
    [InlineData(20)] // at eye height
    public void AGeneratedTerrainMatchesGolden(int frame)
    {
        var result = HostRunner.Run("terrain-generated", Output($"terrain-generated-{frame}"), "--capture", $"{frame}", "--hidden");

        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, (uint)frame);
    }

    [Fact]
    public void TerrainTilesSharingOneSplatMaterialRenderLikeOneTerrain()
    {
        // ADR 0296: the terrain-splat map as 2 × 2 neighbouring tiles of 32 m sharing one material. Self-checked: one
        // packed copy of the layer arrays. The frame must match the one-terrain golden: no seam at the tile edges.
        var result = HostRunner.Run("terrain-splat", Output("terrain-splat-tiles"), "--capture", "10", "--count", "4", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        // Half the default share of differing pixels: on moltenvk the tiles differ in ~500 pixels (the weights' last half
        // cell at the edges), and ~1750 without the neighbours' normals across the edges.
        Gates.AssertMatchesGolden(result, 10, maxDifferingPercent: 0.25, goldenFile: "terrain-splat_frame0010.png");
    }

    [Fact]
    public void CompressedSplatArraysRenderCleanlyAndMatchGolden()
    {
        // ADR 0301: the same terrain with compression: auto layers: BC7 sRGB, BC5, BC7 UNORM and a BC4 height array.
        var result = HostRunner.Run("terrain-splat-compressed", Output("terrain-splat-compressed"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void SplatLayersEightToElevenRenderFromTheThirdMap()
    {
        // Self-checked colours (no golden): layers 0, 4, 9 and 11 where painted, and no layer 8 aliased from the second
        // map on a terrain with two maps.
        var result = HostRunner.Run("terrain-splat-layers", Output("terrain-splat-layers"), "--capture", "5", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Assert.Single(result.Captures);
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TerrainSplatFramesAllocateNothingWhileTheCameraOrbits()
    {
        const int warmup = 150, measured = 240;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "terrain-splat", Output("terrain-splat-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Terrain splat frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TerrainBlendRendersCleanlyAndMatchesGolden()
    {
        // ADR 0175: the near boulders' feet take on the ground through the terrain macro texture; the far ones keep a seam.
        var result = HostRunner.Run("terrain-blend", Output("terrain-blend"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void TerrainBlendFramesAllocateNothingWhileTheCameraOrbits()
    {
        const int warmup = 150, measured = 240;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "terrain-blend", Output("terrain-blend-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Terrain blend frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }
}
