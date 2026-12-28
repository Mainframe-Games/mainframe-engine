namespace MainframeEngine.RenderTests;

/// <summary>ADR 0151: vertex streams, <see cref="MultiMesh"/>, visibility ranges and <see cref="FoliageMaterial3D"/>.</summary>
public class ForestFeatureTests
{
    private static string Output(string scene) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, scene);

    [Fact]
    public void VertexColoursMultiplyTheAlbedoAndMatchGolden()
    {
        var result = HostRunner.Run("vertex-colors", Output("vertex-colors"), "--capture", "10", "--hidden");

        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void AThousandMultiMeshInstancesDrawInOneDrawAndMatchGolden()
    {
        var result = HostRunner.Run("multimesh", Output("multimesh"), "--capture", "20", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 20);
    }

    [Fact]
    public void FiftyThousandMultiMeshInstancesAllocateNothingPerFrame()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("multimesh", Output("multimesh-50k-alloc"), "--count", "50000", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"50k-instance multimesh frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void MultiMeshesDrawnForTheFirstTimeAllocateNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("many-multimeshes", Output("many-multimeshes-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Multimeshes that came into view allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TilesOfALandThatComeInAllocateLittle()
    {
        const int warmup = 480, measured = 240;
        var result = HostRunner.Run("streamed-land", Output("streamed-land-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        // Three tiles in 30 frames. What is left, about 17 kB for each, are the renderer's objects for the meshes of its ground and the cell itself; trees, grass, rivers and the
        // weight maps, which took 210 kB, come ready from the workers.
        var most = result.MeasuredFrames * 3_000L;
        Assert.True(result.AllocatedBytes <= most, $"Tiles that came in allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames, more than {most}.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void PlantsOfAKindThatComesNearForTheFirstTimeAllocateNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("plants-come-near", Output("plants-come-near-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Plants that came near allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void HiddenMeshesShownForTheFirstTimeAllocateNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("hidden-meshes", Output("hidden-meshes-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Meshes that were shown allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void FiftyThousandMultiMeshInstancesCostAlmostNoCpu()
    {
        // The CPU cost of a frame does not grow with the instances of a static multimesh (one item, one draw per pass):
        // 50,000 instances cost the same CPU time per frame as one, within 1 ms. Enforced on Release builds on a GPU device
        // (as the 10k-instance bar); other runs report the numbers, so a CPU device (lavapipe, ~2 min for the full windows)
        // measures a short window only.
        var many = HostRunner.Run("multimesh", Output("multimesh-50k-perf"), "--count", "50000", "--perf", "60:240", "--perf-on-cpu", "10:30",
            "--no-validation", "--hidden");
        var one = HostRunner.Run("multimesh", Output("multimesh-1-perf"), "--count", "1", "--perf", "60:240", "--perf-on-cpu", "10:30",
            "--no-validation", "--hidden");

        Assert.True(many.SceneCheckFailures.Count == 0, string.Join("\n", many.SceneCheckFailures));
        Assert.True(one.SceneCheckFailures.Count == 0, string.Join("\n", one.SceneCheckFailures));
        TestContext.Current.SendDiagnosticMessage(
            $"multimesh ({many.Configuration}, {many.DeviceName}): CPU {many.AverageCpuFrameMs:0.00} ms per frame with 50k instances, " +
            $"{one.AverageCpuFrameMs:0.00} ms with 1; wall clock {many.AverageFrameMs:0.00} / {one.AverageFrameMs:0.00} ms; {many.MeshDrawCalls} draws");
        Assert.True(many.MeshDrawCalls <= 4, $"{many.MeshDrawCalls} draws for 50k instances in one multimesh.");
        if (many.Configuration == "Release" && !many.IsCpuDevice)
            Assert.True(many.AverageCpuFrameMs - one.AverageCpuFrameMs < 1.0,
                $"50k multimesh instances cost {many.AverageCpuFrameMs:0.00} ms of CPU per frame, 1 instance {one.AverageCpuFrameMs:0.00} ms.");
    }

    [Fact]
    public void FoliageSwaysInTheWindAndMatchesGolden()
    {
        // t = 90 / 60 s under a fixed wind; the still run (--count 1: no wind) must differ (the leaves and their shadows moved).
        var windy = HostRunner.Run("foliage-wind", Output("foliage-wind"), "--capture", "90", "--hidden");
        var still = HostRunner.Run("foliage-wind", Output("foliage-still"), "--capture", "90", "--count", "1", "--hidden");

        Gates.AssertValidationClean(windy);
        Gates.AssertValidationClean(still);
        Gates.AssertMatchesGolden(windy, 90);
        var comparison = ImageComparison.Compare(Png.ReadRgba8(windy.Captures[0].Path), Png.ReadRgba8(still.Captures[0].Path), channelTolerance: 8);
        Assert.True(comparison.DifferingPixels > comparison.TotalPixels / 100,
            $"Only {comparison.DifferingPixels} of {comparison.TotalPixels} pixels moved with the wind on.");
    }

    [Fact]
    public void GustsVaryTheSimpleWind()
    {
        // G8e.5 (ADR 0278): WindGusts scales the simple wind's strength by the rolling gust field, so at the same time the
        // cards stand elsewhere than under the steady wind (whose frame matches the existing golden, unchanged).
        var gusty = HostRunner.Run("foliage-wind", Output("foliage-gusts"), "--capture", "90", "--count", "2", "--hidden");
        var steady = HostRunner.Run("foliage-wind", Output("foliage-gusts-steady"), "--capture", "90", "--hidden");
        Gates.AssertValidationClean(gusty);
        Gates.AssertMatchesGolden(gusty, 90, goldenFile: "foliage-gusts_frame0090.png");
        Gates.AssertMatchesGolden(steady, 90);
        var comparison = ImageComparison.Compare(Png.ReadRgba8(gusty.Captures[0].Path), Png.ReadRgba8(steady.Captures[0].Path), channelTolerance: 8);
        TestContext.Current.SendDiagnosticMessage($"Gusts moved {comparison.DifferingPixels} of {comparison.TotalPixels} pixels");
        Assert.True(comparison.DifferingPixels > comparison.TotalPixels / 200,
            $"Only {comparison.DifferingPixels} of {comparison.TotalPixels} pixels differ with gusts on.");
    }

    [Fact]
    public void FoliageSteadyStateAllocatesNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("foliage-wind", Output("foliage-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Foliage frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
