using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0302, texture streaming phase 1: mip requests from texel density for meshes and terrain layers, checked by the
/// scene against the formula at the driver's render height; validation-clean and allocation-free with the dev overlay's
/// Textures panel open. No goldens: nothing streams, so the image is unchanged by requests.
/// </summary>
public class TextureRequestTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void RequestsFollowDensityDistanceAndPaintedLayers()
    {
        var result = HostRunner.Run("texture-requests", Output("texture-requests"), "--frames", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void RequestFramesAllocateNothingWithTheTexturesPanelOpen()
    {
        const int warmup = 150, measured = 240; // as the terrain gates: chunks settle over the first frames
        var result = HostRunner.Run("texture-requests", Output("texture-requests-alloc"), "--count", "1", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Texture request frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
