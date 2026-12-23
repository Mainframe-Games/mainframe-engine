using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// GPU instance sources (docs/shaders/compute.md#gpu-instance-sources, GPU-driven rendering phase 2): a compute pass writes
/// 3 of 10 instances and their count, and the renderer draws exactly those, with indirect draws, in the colour pass, the
/// depth prepass, the object-id pass (picking) and the shadow passes; their last-frame instances give motion vectors;
/// bounds outside the frustums draw nothing; and steady frames allocate nothing. The scene checks itself
/// (<c>Scenes/GpuInstanceScenes.cs</c>).
/// </summary>
public class GpuInstanceTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static void AssertClean(HostResult result)
    {
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void GpuInstancesDrawWrittenCount()
    {
        const uint frame = 20;
        var result = HostRunner.Run("gpu-instances", Output("gpu-instances"), "--capture", $"{frame}", "--prepass", "--hidden");
        AssertClean(result);
        Gates.AssertMatchesGolden(result, frame);
    }

    [Fact]
    public void GpuInstancesSurviveResize()
    {
        const uint frame = 20;
        var result = HostRunner.Run("gpu-instances", Output("gpu-instances-resized"), "--capture", $"{frame}", "--count", "4", "--prepass", "--hidden");
        AssertClean(result);
        Gates.AssertMatchesGolden(result, frame, goldenFile: "gpu-instances_frame0020.png");
    }

    [Fact]
    public void GpuInstancesWriteMotionVectors()
    {
        var result = HostRunner.Run("gpu-instances", Output("gpu-instances-velocity"), "--capture", "20", "--count", "1", "--velocity-view", "--hidden");
        AssertClean(result);
        var moving = PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 20), steps: 1);
        TestContext.Current.SendDiagnosticMessage($"GPU instances with last frame's: {moving} moving pixels");
        Assert.True(moving > 200, $"only {moving} pixels move");
    }

    [Fact]
    public void GpuInstancesWithoutPreviousHaveNoVelocity()
    {
        var result = HostRunner.Run("gpu-instances", Output("gpu-instances-no-previous"), "--capture", "20", "--count", "2", "--velocity-view", "--hidden");
        AssertClean(result);
        Assert.Equal(0, PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 20), steps: 1));
    }

    // #300: CPU multimesh instances moved every frame write their own motion with KeepPreviousTransforms, none without.
    [Fact]
    public void MovingMultiMeshInstancesWriteMotionVectors()
    {
        var result = HostRunner.Run("multimesh-motion", Output("multimesh-motion-velocity"), "--capture", "20", "--count", "1", "--velocity-view", "--hidden");
        AssertClean(result);
        var moving = PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 20), steps: 1);
        TestContext.Current.SendDiagnosticMessage($"CPU multimesh with last frame's instances: {moving} moving pixels");
        Assert.True(moving > 200, $"only {moving} pixels move");
    }

    [Fact]
    public void MovingMultiMeshInstancesWithoutTheFlagHaveNoVelocity()
    {
        var result = HostRunner.Run("multimesh-motion", Output("multimesh-motion-off"), "--capture", "20", "--count", "2", "--velocity-view", "--hidden");
        AssertClean(result);
        Assert.Equal(0, PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 20), steps: 1));
    }

    [Fact]
    public void AMultiMeshThatStopsHasNoVelocity()
    {
        // Moved on even frames only: frame 21 (odd) keeps frame 20's transforms, so it must not draw last frame's motion.
        var result = HostRunner.Run("multimesh-motion", Output("multimesh-motion-stop"), "--capture", "20,21", "--count", "3", "--velocity-view", "--hidden");
        AssertClean(result);
        Assert.True(PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 20), steps: 1) > 200, "frame 20 moved but writes no motion");
        Assert.Equal(0, PostProcessingTests.CountMoving(PostProcessingTests.Capture(result, 21), steps: 1));
    }

    [Fact]
    public void GpuInstancesCulledByBounds() =>
        AssertClean(HostRunner.Run("gpu-instances", Output("gpu-instances-culled"), "--frames", "20", "--count", "3", "--prepass", "--hidden"));

    [Fact]
    public void GpuInstancesAllocateNothingPerFrame()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("gpu-instances", Output("gpu-instances-alloc"), "--count", "1", "--velocity-view", "--alloc", $"{warmup}:{measured}", "--hidden");
        AssertClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"GPU instance frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }
}
