using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0444: screen-space global illumination. The <c>ssgi</c> scene checks itself: a white floor takes the colour of the
/// sunlit walls beside it with it on, and not with it off. Every run is validation-clean.
/// </summary>
public class SsgiTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static HostResult Run(string name, int count, params string[] args)
    {
        var result = HostRunner.Run("ssgi", Output(name), [.. args, "--count", $"{count}", "--hidden"]);
        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        return result;
    }

    [Fact]
    public void WallsColourTheFloorBesideThem() =>
        Gates.AssertMatchesGolden(Run("ssgi", 0, "--capture", $"{SsgiScene.CheckFrame}"), SsgiScene.CheckFrame);

    [Fact]
    public void WithoutItTheFloorStaysNeutral() => Run("ssgi-off", 1, "--capture", $"{SsgiScene.CheckFrame}");

    [Fact]
    public void ItSharesItsImageWithSsaoAndContactShadows() => Run("ssgi-ssao", 2, "--capture", $"{SsgiScene.CheckFrame}");

    [Fact]
    public void ItSwitchesOnAndOffWhileRunning() =>
        Run("ssgi-switch", 3, "--capture", $"{SsgiScene.EnableFrame},{SsgiScene.EnableFrame + 3},{SsgiScene.DisableFrame},{SsgiScene.DisableFrame + 2}");

    [Fact]
    public void ItAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = Run("ssgi-alloc", 4, "--aa", "taa", "--alloc", $"{warmup}:{measured}");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Screen-space GI allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }
}
