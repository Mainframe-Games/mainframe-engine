using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0301: block-compressed textures on the GPU (encoded PNGs, KTX2 as stored), each with the format and mip count its
/// slot asks for; the CPU-decode fallback when the device lacks a format. Validation-clean, self-checked, matching golden.
/// </summary>
public class TextureCompressionTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void BlockFormatsUploadWithTheirSlotsFormatAndMatchGolden()
    {
        var result = HostRunner.Run("texture-compression", Output("texture-compression"), "--capture", "6", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 6);
    }

    [Fact]
    public void MissingFormatDecodesOnTheCpu()
    {
        var result = HostRunner.Run("texture-compression-decode", Output("texture-compression-decode"), "--frames", "8", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }
}
