using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0299: water's screen-space reflections at strategy-camera distances (<c>water-ssr-far</c>: a calm sea, a bright
/// red tower on the shore). The Hi-Z trace reaches the top of the tower's mirror image at a 20° pitch, and a 60 m
/// <see cref="RenderServer.WaterSsrMaxDistance"/> cuts it off; at 48° (260 m and 1000 m) the mirror images reflect in the
/// lower third of the screen too; rays that would need a canopy's underside fall back to the sky. Each run logs what
/// limits the reflection (the diagnosis of issue #259). Every run is validation-clean, and the trace allocates nothing
/// per frame with the camera moving under TAA.
/// </summary>
public class WaterSsrFarTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static HostResult Run(int view, string name)
    {
        var result = HostRunner.Run("water-ssr-far", Output(name), "--capture", "20,30,40", "--frames", "45", "--count", $"{view}", "--hidden");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        return result;
    }

    [Fact]
    public void TheDistanceReachesTallObjectsAtLowPitch() => Run(1, "water-ssr-far");

    [Fact]
    public void ShoreReflectsAt260m() => Run(2, "water-ssr-far-260");

    [Fact]
    public void ShoreReflectsAt1000m() => Run(3, "water-ssr-far-1000");

    [Fact]
    public void BackFacesFallBackToTheSky() => Run(4, "water-ssr-far-canopy");

    // Issue #298: a lagoon of the ocean's default material mirrors a lit tower from a low camera.
    [Fact]
    public void TheLagoonMirrorsTheShore() => Run(5, "water-ssr-far-lagoon");

    // ReflectionRipple: the same mirror image with fewer pixels scattered past its edges.
    [Fact]
    public void CalmReflectionsHaveLessSpeckle() => Run(6, "water-ssr-far-ripple");

    [Fact]
    public void TheTraceAllocatesNothingPerFrame()
    {
        const int warmup = 150, measured = 240;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "water-ssr-far", Output("water-ssr-far-alloc"), "--alloc", $"{warmup}:{measured}", "--aa", "taa", "--count", "3", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"water-ssr-far allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames; per-frame code must not allocate.");
        Gates.AssertValidationClean(result);
    }
}
