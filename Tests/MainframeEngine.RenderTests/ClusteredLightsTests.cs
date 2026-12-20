using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0306 (issue #301): 200 unshadowed omni lights over a floor all light it through the froxel clusters, not only the
/// 16 nearest the camera. Validation-clean, self-checked, matching golden, allocation-free while the lamps move.
/// </summary>
public class ClusteredLightsTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void TwoHundredUnshadowedLampsLightTheFloor()
    {
        var result = HostRunner.Run("clustered-lights", Output("clustered-lights"), "--capture", $"{ClusteredLightsScene.Captured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, ClusteredLightsScene.Captured);

        // The far half of the floor (the upper rows of the image, beyond the 16 lamps nearest the camera) is lit too.
        var image = Png.ReadRgba8(result.Captures.Single().Path);
        var farLit = LitPixels(image, 0, image.Height / 2);
        var nearLit = LitPixels(image, image.Height / 2, image.Height);
        var half = image.Width * (image.Height / 2);
        TestContext.Current.SendDiagnosticMessage($"Lit pixels: far half {farLit}, near half {nearLit} of {half}");
        Assert.True(farLit > half / 8, $"only {farLit} of {half} pixels in the far half are lit: the far lamps do not light the floor");
        Assert.True(nearLit > half / 4, $"only {nearLit} of {half} pixels in the near half are lit");
    }

    [Fact]
    public void BinningMovingLampsAllocatesNothing()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("clustered-lights", Output("clustered-lights-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Clustered light frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    // Pixels in rows [from, to) brighter than the ambient-lit floor.
    private static int LitPixels(PngImage image, int from, int to)
    {
        var lit = 0;
        for (var y = from; y < to; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var i = (y * image.Width + x) * 4;
                if (image.Pixels[i] + image.Pixels[i + 1] + image.Pixels[i + 2] > 120)
                    lit++;
            }
        }

        return lit;
    }
}
