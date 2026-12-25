using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>What Studio looks like, and that it allocates nothing while nothing changes (docs/audio/daw.md, issue #387).</summary>
public class StudioRenderTests
{
    [Theory]
    [InlineData("empty", "1280x720")]
    [InlineData("matrix", "1440x900")]
    [InlineData("fx", "1440x900")]
    [InlineData("plugin", "1280x720")]
    public void MatchesItsGolden(string show, string size)
    {
        var result = HostRunner.Run("studio-" + show, Output(show), "--capture", "40", "--frames", "42", "--size", size, "--hidden");
        AssertGolden(result);
    }

    [Theory]
    [InlineData("song", "1280x720")]
    [InlineData("adaptive", "1280x720")]
    [InlineData("curves", "1280x720")]
    [InlineData("osc", "1440x900")]
    [InlineData("impact", "1280x720")]
    [InlineData("granular", "1280x720")]
    public void MatchesItsGoldenAndAllocatesNothing(string show, string size)
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("studio-" + show, Output(show), "--capture", "40", "--alloc", $"{warmup}:{measured}", "--size", size, "--hidden");
        AssertGolden(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Studio allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    private static void AssertGolden(HostResult result)
    {
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, Assert.Single(result.Captures).Frame);
    }

    private static string Output(string show) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "studio-" + show);
}
