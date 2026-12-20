using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// G8c.10/G8c.11 (ADR 0298): the open ocean (<c>OceanScene</c> in the host). A 40 km sea plane with the ocean exports of
/// <see cref="WaterMaterial3D"/> holds up from 70 m to 2300 m (no repeating ripples, crests following the wind, surf foam
/// whose coverage holds with distance, no ribbon-edge bands), and <see cref="Ocean3D"/> displaces the waves on a
/// crack-free grid whose water queries match the drawn surface.
/// </summary>
public class OceanRenderTests
{
    private static string Output(string scene) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, scene);

    private static HostResult Run(string scene, params string[] args) =>
        HostRunner.Run(scene, Output(scene), [.. args, "--size", "480x270", "--hidden"]);

    private static void AssertChecks(HostResult result)
    {
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TheSeaPlaneFromTheStrategyViewMatchesGoldens()
    {
        var result = Run("ocean", "--capture", "10,20,30");
        AssertChecks(result);
        Gates.AssertMatchesGolden(result, 10);
        Gates.AssertMatchesGolden(result, 20);
        Gates.AssertMatchesGolden(result, 30);
    }

    [Fact]
    public void OceanSurfaceHasNoRepeatAtDistance() => AssertChecks(Run("ocean-tiling", "--capture", "10,20,30"));

    [Fact]
    public void OceanTilingMetricSeesTodaysRepeat() => AssertChecks(Run("ocean-tiling-today", "--capture", "30"));

    [Fact]
    public void OceanNormalsFollowWind() => AssertChecks(Run("ocean-wind", "--capture", "10,20"));

    [Fact]
    public void OceanCalmWithoutWind() => AssertChecks(Run("ocean-calm", "--capture", "10,20"));

    [Fact]
    public void OceanSurfFoamOnPlainPlane()
    {
        // 10 and 20 at 70 m; above the reef ten band phases with foam and one frame without at 70 m (21-31), and ten
        // pairs with and without foam at 2300 m (40-59).
        var frames = string.Join(",", Enumerable.Range(21, 11).Concat(Enumerable.Range(40, 20)).Prepend(20).Prepend(10)
            .Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        AssertChecks(Run("ocean-surf", "--capture", frames));
    }

    [Fact]
    public void OceanFoamCoverageHoldsWithDistance() => AssertChecks(Run("ocean-coverage", "--capture", "10,20,30,40"));

    [Fact]
    public void OceanPlaneHasNoEdgeBands() => AssertChecks(Run("ocean-edge", "--capture", "10,20,30"));

    [Fact]
    public void Ocean3DWavesMatchGolden()
    {
        var result = Run("ocean-waves", "--capture", "30");
        AssertChecks(result);
        Gates.AssertMatchesGolden(result, 30);
    }

    [Fact]
    public void OceanQueriesMatchRenderedSurface() => AssertChecks(Run("ocean-queries", "--capture", "10,20"));

    [Fact]
    public void OceanGridHasNoCracks()
    {
        var frames = string.Join(",", Enumerable.Range(1, 120).Select(f => (f + 5).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        AssertChecks(Run("ocean-cracks", "--capture", frames));
    }

    [Fact]
    public void OceanGridHasNoSeamsOverBlendedWater() => AssertChecks(Run("ocean-seams", "--capture", "10,20"));

    [Fact]
    public void OceanFramesAllocateNothingWhileTheCameraFliesAndZooms()
    {
        const int warmup = 240, measured = 240; // one whole fly cycle first: every ring variant's mesh is uploaded
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "ocean-fly", Output("ocean-fly-alloc"), "--alloc", $"{warmup}:{measured}", "--aa", "taa", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Ocean frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void Ocean3DStaysValidationCleanThroughAResize()
    {
        var result = HostRunner.Run("ocean-fly", Output("ocean-fly-resize"), "--frames", "40", "--resize", "400x300@20", "--hidden");
        AssertChecks(result);
    }
}
