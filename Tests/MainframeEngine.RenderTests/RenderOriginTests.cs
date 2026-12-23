using System.Globalization;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>#440 (ADR 0323): positions on the GPU are relative to an origin near the camera, and nobody can see it.</summary>
public class RenderOriginTests
{
    [Fact]
    public void CameraRelativeRenderingIsPreciseFarFromOrigin()
    {
        var home = Render("render-origin", RenderOriginCase.Home);

        AssertSame(home, Render("render-origin", RenderOriginCase.Far), 0.05);

        // Without the origin the same scene is visibly wrong, so the comparison above can fail.
        var without = ImageComparison.Compare(home, Render("render-origin", RenderOriginCase.FarWithoutOrigin));
        Assert.True(without.DifferingPercent > 0.5, $"only {without.DifferingPercent:F3} % of the pixels differ without a render origin");
    }

    /// <summary>With TAA, whose history and motion vectors span the frame in which the origin moves.</summary>
    [Fact]
    public void MovingTheRenderOriginChangesNothing() =>
        AssertSame(Render("render-origin-taa", RenderOriginCase.PassingWithoutOrigin), Render("render-origin-taa", RenderOriginCase.Passing), 0.3);

    private static void AssertSame(PngImage expected, PngImage actual, double maxPercent)
    {
        var result = ImageComparison.Compare(expected, actual);
        TestContext.Current.SendDiagnosticMessage($"{result.DifferingPercent:F3} % of the pixels differ, by up to {result.MaxChannelDelta}");
        Assert.True(ImageComparison.IsMatch(result, maxPercent), $"{result.DifferingPercent:F3} % of the pixels differ, by up to {result.MaxChannelDelta}");
    }

    private static PngImage Render(string scene, RenderOriginCase place)
    {
        var result = HostRunner.Run(scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, $"{scene}-{place}"),
            "--count", ((int)place).ToString(CultureInfo.InvariantCulture), "--capture", $"{RenderOriginScene.Captured}", "--hidden");
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }
}
