using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0299: water's screen-space reflections at strategy-camera distances (<c>water-ssr-far</c>: a calm sea, a bright
/// red tower on the shore). At 260 m and a 20° pitch the tier's distance misses the top of the tower's mirror image and
/// <see cref="RenderServer.WaterSsrMaxDistance"/> reaches it (self-checked). At 48° (260 m and 1000 m) the scene logs
/// what the reflection finds, without asserting: the diagnosis of issue #259. Every run is validation-clean.
/// </summary>
public class WaterSsrFarTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static void AssertSelfChecks(HostResult result) =>
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));

    [Fact]
    public void TheDistanceReachesTallObjectsAtLowPitch()
    {
        var result = HostRunner.Run("water-ssr-far", Output("water-ssr-far"), "--capture", "20,30,40", "--frames", "45", "--count", "1", "--hidden");
        AssertSelfChecks(result);
        Gates.AssertValidationClean(result);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void DiagnoseTheStrategyView(int view)
    {
        var result = HostRunner.Run("water-ssr-far", Output($"water-ssr-far-{view}"), "--capture", "20,30,40", "--frames", "45", "--count", $"{view}", "--hidden");
        AssertSelfChecks(result);
        Gates.AssertValidationClean(result);
    }
}
