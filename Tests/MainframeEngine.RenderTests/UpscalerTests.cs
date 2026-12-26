using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// DLSS's place in the frame (docs/rendering/post-processing.md#dlss), with a small upscaler of the tests in it: no CI machine
/// has an NVIDIA card. The inputs have the promised sizes, layouts and signs, histories restart when they must, and where an
/// upscaler cannot run the picture is TAAU's.
/// </summary>
public class UpscalerTests
{
    private const string Size = "160x120";
    private const int Supersample = 4;

    private static HostResult Run(string scene, string name, params string[] arguments) =>
        HostRunner.Run(scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "upscaler-" + name), ["--size", Size, "--hidden", .. arguments]);

    private static PngImage Capture(HostResult result) => Png.ReadRgba8(result.Captures[^1].Path);

    private static void AssertClean(HostResult result)
    {
        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
    }

    [Theory]
    [InlineData("0.75")]
    [InlineData("1")] // DLAA
    public void TheUpscalerGetsJitterAndMotionWithTheRightSigns(string scale)
    {
        // Thin edges under a drifting camera: what the test upscaler makes of 40 frames is close to the supersampled frame,
        // and further from it as soon as it reads either sign the other way. At a scale of 1 the jitter stays inside the pixel,
        // so its sign shows only below that.
        string[] drift = ["--scaling", "dlss", "--render-scale", scale, "--capture", "40"];
        var right = Run("taa-edges-drift", $"right-{scale}", [.. drift, "--upscaler", "works"]);
        var jitter = Run("taa-edges-drift", $"jitter-{scale}", [.. drift, "--upscaler", "wrongjitter"]);
        var motion = Run("taa-edges-drift", $"motion-{scale}", [.. drift, "--upscaler", "wrongmotion"]);
        var reference = Run("taa-edges-drift", $"reference-{scale}", "--aa", "none", "--capture", "40",
            "--scale", (HostOptions.CanonicalScale * Supersample).ToString(CultureInfo.InvariantCulture));
        AssertClean(right);
        AssertClean(jitter);
        AssertClean(motion);

        var truth = SupersampledImage.LinearDownsample(Capture(reference), Supersample);
        double good = SupersampledImage.Psnr(Capture(right), truth), wrongJitter = SupersampledImage.Psnr(Capture(jitter), truth),
            wrongMotion = SupersampledImage.Psnr(Capture(motion), truth);
        TestContext.Current.SendDiagnosticMessage($"Scale {scale}: {good:F2} dB, wrong jitter {wrongJitter:F2} dB, wrong motion {wrongMotion:F2} dB");
        Assert.True(scale == "1" || good > wrongJitter + 0.5, $"The jitter's sign: {good:F2} dB, reversed {wrongJitter:F2} dB.");
        Assert.True(good > wrongMotion + 0.5, $"The motion's sign: {good:F2} dB, reversed {wrongMotion:F2} dB.");
    }

    [Theory]
    [InlineData("0.75", null)]
    [InlineData("0.75", "NoInstanceExtension")]
    [InlineData("0.75", "NoDeviceExtension")]
    [InlineData("0.75", "DoesNotStart")]
    [InlineData("1", null)]
    public void WithoutAnUpscalerThePictureIsTaaus(string scale, string? kind)
    {
        string[] common = ["--render-scale", scale, "--capture", "12"];
        var dlss = Run("taa-edges", $"fallback-{scale}-{kind}", [.. common, "--scaling", "dlss", .. kind is null ? Array.Empty<string>() : ["--upscaler", kind]]);
        var taau = Run("taa-edges", $"fallback-{scale}-{kind}-taau", [.. common, "--scaling", "taau", "--aa", "taa"]);
        AssertClean(dlss);
        Gates.AssertValidationClean(taau);
        Assert.Equal(Capture(taau).Pixels, Capture(dlss).Pixels);
    }

    [Fact]
    public void AFrameTheUpscalerDeclinesIsStillDrawn()
    {
        var declined = Run("taa-edges", "declined", "--scaling", "dlss", "--render-scale", "0.75", "--upscaler", "declines", "--capture", "12");
        AssertClean(declined);
        Assert.Contains(Capture(declined).Pixels, p => p > 200 && p < 255); // the white bars
    }

    [Fact]
    public void HistoriesRestartOnCutsAndResizes()
    {
        // A reset, another camera and a resize (taa-ghost --count 1); then new scales, to and from native.
        AssertClean(Run("taa-ghost", "cuts", "--count", "1", "--scaling", "dlss", "--upscaler", "works", "--render-scale", "0.75",
            "--resize", "300x220@40", "--capture", "60"));
        AssertClean(Run("taa-ghost", "to-native", "--scaling", "dlss", "--upscaler", "works", "--render-scale", "0.75",
            "--render-scale-at", "1@20", "--resize", "300x220@40", "--capture", "60"));
        AssertClean(Run("taa-ghost", "from-native", "--scaling", "dlss", "--upscaler", "works", "--render-scale-at", "0.5@20", "--capture", "60"));
    }

    [Fact]
    public void WaterTellsTheUpscalerHowItFlows()
    {
        // A still camera at a stream that flows towards it: down the screen (green above 128), and only for an upscaler.
        string[] still = ["--render-scale", "0.75", "--velocity-view", "--capture", "12"];
        var dlss = Run("water", "water-motion", [.. still, "--scaling", "dlss", "--upscaler", "works"]);
        var taau = Run("water", "water-motion-taau", [.. still, "--scaling", "taau", "--aa", "taa"]);
        AssertClean(dlss);
        AssertClean(taau);

        var (down, up) = Vertical(Capture(dlss));
        TestContext.Current.SendDiagnosticMessage($"{down} pixels move down, {up} up");
        Assert.True(down > 300 && up < down / 20, $"{down} pixels move down, {up} up.");
        Assert.Equal((0, 0), Vertical(Capture(taau)));

        static (int Down, int Up) Vertical(PngImage image)
        {
            int down = 0, up = 0;
            for (var i = 1; i < image.Pixels.Length; i += 4)
            {
                down += image.Pixels[i] > 129 ? 1 : 0;
                up += image.Pixels[i] < 127 ? 1 : 0;
            }

            return (down, up);
        }
    }

    [Fact]
    public void SimulatedWaterTellsTheUpscalerHowItMoves()
    {
        // A still camera above a beach (SurfScene), the sea to its left: the water moves there, and the dry sand does not.
        string[] still = ["--render-scale", "1", "--velocity-view", "--capture", "200"];
        var dlss = Run("surf", "surf-motion", [.. still, "--scaling", "dlss", "--upscaler", "works"]);
        var taau = Run("surf", "surf-motion-taa", [.. still, "--aa", "taa"]);
        AssertClean(dlss);
        AssertClean(taau);

        double sea = Moving(Capture(dlss), 0f, 0.4f), sand = Moving(Capture(dlss), 0.85f, 1f);
        TestContext.Current.SendDiagnosticMessage($"{sea:P0} of the sea moves, {sand:P0} of the sand");
        Assert.True(sea > 0.3, $"{sea:P0} of the sea moves.");
        Assert.Equal(0.0, sand);
        Assert.Equal(0.0, Moving(Capture(taau), 0f, 1f));

        static double Moving(PngImage image, float from, float to)
        {
            var (left, right) = ((int)(from * image.Width), (int)(to * image.Width));
            var moving = 0;
            for (var y = 0; y < image.Height; y++)
                for (var x = left; x < right; x++)
                {
                    var at = (y * image.Width + x) * 4;
                    moving += Math.Abs(image.Pixels[at] - 128) > 1 || Math.Abs(image.Pixels[at + 1] - 128) > 1 ? 1 : 0;
                }

            return moving / (double)((right - left) * image.Height);
        }
    }

    [Theory]
    [InlineData("0.75")]
    [InlineData("0.5")]
    [InlineData("1")] // DLAA
    public void DlssIsCloserToTheTruthThanBilinear(string scale)
    {
        Assert.SkipUnless(DlssMachine.IsInstalled, "DLSS is not on this machine (mfe add dlss).");
        string[] drift = ["--size", "640x480", "--render-scale", scale, "--capture", "40"]; // the last --size counts
        var dlss = Run("taa-edges-drift", $"dlss-{scale}", [.. drift, "--scaling", "dlss", "--upscaler", "dlss"]);
        var taau = Run("taa-edges-drift", $"dlss-{scale}-taau", [.. drift, "--scaling", "taau", "--aa", "taa"]);
        var plain = Run("taa-edges-drift", $"dlss-{scale}-plain", [.. drift, "--scaling", "bilinear", "--aa", "none"]);
        var reference = Run("taa-edges-drift", $"dlss-{scale}-reference", "--size", "640x480", "--aa", "none", "--capture", "40",
            "--scale", (HostOptions.CanonicalScale * Supersample).ToString(CultureInfo.InvariantCulture));
        AssertClean(dlss);
        var truth = SupersampledImage.LinearDownsample(Capture(reference), Supersample);
        double good = SupersampledImage.Psnr(Capture(dlss), truth), bilinear = SupersampledImage.Psnr(Capture(plain), truth);
        TestContext.Current.SendDiagnosticMessage($"Scale {scale}: DLSS {good:F2} dB, TAAU {SupersampledImage.Psnr(Capture(taau), truth):F2} dB, bilinear {bilinear:F2} dB");
        Assert.True(good > bilinear + 1.0, $"DLSS {good:F2} dB, bilinear {bilinear:F2} dB.");
    }

    [Fact]
    public void DlssStartsOverAndAllocatesNothing()
    {
        Assert.SkipUnless(DlssMachine.IsInstalled, "DLSS is not on this machine (mfe add dlss).");
        string[] dlss = ["--size", "640x480", "--scaling", "dlss", "--upscaler", "dlss"];
        AssertClean(Run("taa-ghost", "dlss-cuts", [.. dlss, "--count", "1", "--render-scale", "0.75", "--resize", "600x440@40", "--capture", "60"]));
        AssertClean(Run("taa-ghost", "dlss-to-native", [.. dlss, "--render-scale", "0.75", "--render-scale-at", "1@20", "--resize", "600x440@40", "--capture", "60"]));
        const int measured = 240;
        var result = Run("taa-ghost", "dlss-alloc", [.. dlss, "--render-scale", "0.75", "--alloc", $"60:{measured}"]);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"{result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    [Theory]
    [InlineData("taa-ghost")]
    [InlineData("water")]
    [InlineData("water-refraction")]
    [InlineData("ocean")]
    [InlineData("surf")]
    public void TheUpscalerAllocatesNothingPerFrame(string scene)
    {
        const int warmup = 150, measured = 240; // the water scenes orbit in 120 frames
        var result = Run(scene, $"alloc-{scene}", "--scaling", "dlss", "--upscaler", "works", "--render-scale", "0.75", "--alloc", $"{warmup}:{measured}");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"{result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
