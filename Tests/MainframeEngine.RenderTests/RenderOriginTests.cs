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

    /// <summary>
    /// Whole scenes with an origin forced on them, against the same without one. What does not subtract the origin is gone or somewhere
    /// else, and a pattern that is not fixed to the world (waves, wind, clouds, fog, terrain textures) has shifted.
    /// </summary>
    [Theory]
    [InlineData("forest-mini", 60, 1.0)] // 0.495 % on MoltenVK, leaf edges; splat terrain, trees and grass in the wind, a river, fog, probes, TAAU
    [InlineData("tree-forest-g8e", 30, 0.5)] // the sway and tint of each tree
    [InlineData("ocean", 10, 1.5)] // glints of one pixel, which come and go with the last bit of a position
    [InlineData("ocean-waves", 10, 0.5)] // the displaced surface
    [InlineData("water", 10, 0.5)]
    [InlineData("water-underwater", 10, 0.5)] // caustics
    [InlineData("terrain-splat-layers", 10, 0.5)]
    [InlineData("terrain-faceted", 10, 0.5)]
    [InlineData("terrain-blend", 10, 0.5)]
    [InlineData("terrain-foliage", 10, 0.5)]
    [InlineData("clouds", 10, 0.5)]
    [InlineData("clouds-volumetric", 20, 0.5)]
    [InlineData("volumetric-fog", 30, 0.5)]
    [InlineData("spatial-shaders", 20, 0.5)] // a game's shaders, with patterns that read places in the world
    [InlineData("spatial-globals", 20, 0.5)] // a place in the world in a global parameter
    [InlineData("gpu-instances", 20, 0.5)] // instances a game's compute pass writes in the world
    public void AWholeSceneLooksTheSameWithARenderOrigin(string scene, int frame, double maxPercent)
    {
        var none = new Dictionary<string, string>();
        var origin = new Dictionary<string, string> { [OriginVariable] = "1024,-2048" };
        AssertSame(RenderWhole(scene, frame, none, "without"), RenderWhole(scene, frame, origin, "with"), maxPercent);
    }

    private const string OriginVariable = "RENDER_ORIGIN"; // read by RenderTestGame

    private static PngImage RenderWhole(string scene, int frame, Dictionary<string, string> environment, string name)
    {
        var result = HostRunner.RunWithEnvironment(environment, scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, $"render-origin-{name}", scene),
            "--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden");
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }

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
