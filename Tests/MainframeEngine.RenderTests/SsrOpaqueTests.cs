using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0299: opaque screen-space reflections. The <c>ssr-opaque</c> scene checks itself (a glossy metal floor reflects a
/// glowing slab with SSR on and not with it off, a rough strip keeps the sky's reflection, a frame without a history falls
/// back to it, a sub-viewport reflects its own world); the SSR frame matches its golden. Every run is validation-clean.
/// </summary>
public class SsrOpaqueTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static void AssertSelfChecks(HostResult result) =>
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));

    private static HostResult Run(string name, int count, params string[] args) =>
        HostRunner.Run("ssr-opaque", Output(name), [.. args, "--count", $"{count}", "--hidden"]);

    [Fact]
    public void OpaqueSsrReflectsBelowTheCutoff()
    {
        var result = Run("ssr-opaque", 0, "--capture", $"{SsrOpaqueScene.CheckFrame}");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
        Gates.AssertMatchesGolden(result, SsrOpaqueScene.CheckFrame);
    }

    [Fact]
    public void RoughSurfacesKeepTheProbeReflection()
    {
        // SSR off: neither probe shows the slab, so the colour in the SSR run comes from SSR alone (and the rough strip's
        // probe, not red there either, kept the sky's reflection).
        var result = Run("ssr-opaque-off", 1, "--capture", $"{SsrOpaqueScene.CheckFrame}");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void NoHistoryFallsBackToTheSky()
    {
        var result = Run("ssr-opaque-history", 3, "--capture", $"{SsrOpaqueScene.EnableFrame},{SsrOpaqueScene.EnableFrame + 3}");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void SubViewportsKeepTheirOwnHistory()
    {
        var result = Run("ssr-opaque-subviewport", 2, "--capture", $"{SsrOpaqueScene.CheckFrame}", "--frames", "20");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void OpaqueSsrAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = Run("ssr-opaque-alloc", 4, "--aa", "taa", "--alloc", $"{warmup}:{measured}");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Opaque SSR allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
