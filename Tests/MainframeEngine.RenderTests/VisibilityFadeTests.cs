using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// #309: the dithered visibility-range fade. A node and its stand-in in the middle of their bands share the pixels
/// between them without holes, with and without the depth prepass (TAA); validation-clean, matching golden,
/// allocation-free.
/// </summary>
public class VisibilityFadeTests
{
    private const uint Frame = 6;
    private const uint TaaFrame = 30;

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void ANodeAndItsStandInShareThePixelsAndMatchGolden()
    {
        var result = HostRunner.Run("visibility-fade", Output("visibility-fade"), "--capture", $"{Frame}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, Frame);

        // The stable Bayer dither at a fade of one half: about half red, half blue, and no green wall between them.
        var (red, blue, green) = PairPixels(Png.ReadRgba8(result.Captures.Single(c => c.Frame == Frame).Path));
        var total = red + blue + green;
        TestContext.Current.SendDiagnosticMessage($"Pair region: red {red}, blue {blue}, green {green}");
        Assert.True(green < total / 100, $"{green} of {total} pixels show the wall through the pair");
        Assert.InRange(red, total * 3 / 10, total * 7 / 10);
        Assert.InRange(blue, total * 3 / 10, total * 7 / 10);
    }

    [Fact]
    public void WithTheDepthPrepassThePairStillLeavesNoHoles()
    {
        // TAA runs the depth prepass: the fading surfaces dither there and the scene pass draws them EQUAL; the history
        // averages the per-frame noise into a blend of the two colours.
        var result = HostRunner.Run("visibility-fade-taa", Output("visibility-fade-taa"), "--capture", $"{TaaFrame}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == TaaFrame).Path);
        var (r, g, b) = PairMean(image);
        TestContext.Current.SendDiagnosticMessage($"Pair region mean with TAA: r {r:0}, g {g:0}, b {b:0}");
        Assert.True(g < 0.5 * Math.Min(r, b), $"the wall shows through the pair with TAA (mean r {r:0}, g {g:0}, b {b:0})");
        Assert.True(r > 0.4 * b && b > 0.4 * r, $"the pair is not a blend of both colours (mean r {r:0}, b {b:0})");
    }

    [Fact]
    public void FadingFramesAllocateNothing()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("visibility-fade", Output("visibility-fade-alloc"), "--count", "1", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"fading frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    // The pair's front face: a square of ±4 % of the height around the centre of the frame (the camera looks at it).
    private static IEnumerable<(byte R, byte G, byte B)> PairRegion(PngImage image)
    {
        var half = image.Height * 4 / 100;
        for (var y = image.Height / 2 - half; y < image.Height / 2 + half; y++)
            for (var x = image.Width / 2 - half; x < image.Width / 2 + half; x++)
            {
                var i = (y * image.Width + x) * 4;
                yield return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
            }
    }

    private static (int Red, int Blue, int Green) PairPixels(PngImage image)
    {
        int red = 0, blue = 0, green = 0;
        foreach (var (r, g, b) in PairRegion(image))
        {
            if (g >= r && g >= b)
                green++;
            else if (r > b)
                red++;
            else
                blue++;
        }

        return (red, blue, green);
    }

    private static (double R, double G, double B) PairMean(PngImage image)
    {
        double r = 0, g = 0, b = 0;
        var n = 0;
        foreach (var p in PairRegion(image))
        {
            (r, g, b) = (r + p.R, g + p.G, b + p.B);
            n++;
        }

        return (r / n, g / n, b / n);
    }
}
