using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>ADR 0449: the sand of a beach with an <see cref="Ecs.Surf"/> (<c>SurfScene</c> in the host).</summary>
public class SurfRenderTests
{
    private static HostResult Run(string name, params string[] args) =>
        HostRunner.Run("surf-tracks", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name), [.. args, "--size", "320x240", "--hidden"]);

    [Fact]
    public void SandKeepsTracksUntilAWaveTakesThem()
    {
        var result = Run("surf-tracks", "--capture", "200,440");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TracksAllocateNothingPerFrame()
    {
        const int warmup = 105, measured = 120; // after the ball has pressed, before the dents are read
        var result = Run("alloc-surf-tracks", "--alloc", $"{warmup}:{measured}");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"{result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
