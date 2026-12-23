using System.Globalization;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0166: temporal anti-aliasing. Edges converge towards a supersampled reference, a moving object leaves no trail,
/// foliage in the wind resolves without smearing, history resets on cuts and resizes, and the resolve allocates nothing.
/// Every run is validation-clean.
/// </summary>
public class TaaTests
{
    // Small windows keep the 4× supersampled reference cheap: 160 × 120 points (× the canonical scale in pixels).
    private const string Size = "160x120";
    private const int Supersample = 4;

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static PngImage Capture(HostResult result, uint frame) => Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);

    private static string Invariant(float value) => value.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public void TaaConvergesTowardsTheSupersampledEdges()
    {
        const uint frame = 40;
        var none = HostRunner.Run("taa-edges", Output("taa-edges-none"), "--size", Size, "--capture", "2", "--aa", "none", "--hidden");
        var taa = HostRunner.Run("taa-edges", Output("taa-edges"), "--size", Size, "--capture", frame.ToString(CultureInfo.InvariantCulture),
            "--aa", "taa", "--hidden");
        var reference = HostRunner.Run("taa-edges", Output("taa-edges-reference"), "--size", Size, "--capture", "2", "--aa", "none",
            "--scale", Invariant(HostOptions.CanonicalScale * Supersample), "--hidden");
        Gates.AssertValidationClean(none);
        Gates.AssertValidationClean(taa);
        Gates.AssertValidationClean(reference);

        var truth = LinearDownsample(Capture(reference, 2), Supersample);
        var aliased = MeanError(Capture(none, 2), truth);
        var resolved = MeanError(Capture(taa, frame), truth);
        TestContext.Current.SendDiagnosticMessage($"Mean error against the {Supersample}× supersampled frame: no AA {aliased:F3}, TAA {resolved:F3}");
        Assert.True(resolved < 0.6 * aliased, $"TAA's edges ({resolved:F3}) are not much closer to the supersampled ones than no AA's ({aliased:F3}).");
        Gates.AssertMatchesGolden(taa, frame);
    }

    [Fact]
    public void TaaReplacesFxaaAndLeavesTheOverlaySharp()
    {
        // The FXAA scene (an oblique white box, a red screen-gizmo square in the overlay pass) with TAA instead: the box's
        // edges are blended, the gizmo — drawn after TAA and its sharpen, like the canvas and UI — is exact.
        const uint frame = 30;
        var at = frame.ToString(CultureInfo.InvariantCulture);
        var taa = HostRunner.Run("fxaa", Output("fxaa-taa"), "--capture", at, "--aa", "taa", "--hidden");
        var none = HostRunner.Run("fxaa", Output("fxaa-taa-off"), "--capture", at, "--aa", "none", "--hidden");
        Gates.AssertValidationClean(taa);
        Gates.AssertValidationClean(none);
        var smooth = Capture(taa, frame);
        var aliased = Capture(none, frame);

        int blended = 0, blendedWithout = 0;
        for (var i = 0; i < smooth.Pixels.Length; i += 4)
        {
            blended += smooth.Pixels[i + 1] is > 40 and < 180 ? 1 : 0;
            blendedWithout += aliased.Pixels[i + 1] is > 40 and < 180 ? 1 : 0;
        }

        TestContext.Current.SendDiagnosticMessage($"Blended edge pixels: TAA {blended}, none {blendedWithout}");
        Assert.True(blended > 200 && blended > 10 * (blendedWithout + 1), $"TAA blended {blended} edge pixels (none: {blendedWithout})");

        var scale = smooth.Width / 320;
        var (min, max) = FxaaScene.GizmoRect;
        int x0 = (int)min.X * scale, y0 = (int)min.Y * scale, x1 = (int)max.X * scale - 1, y1 = (int)max.Y * scale - 1;
        foreach (var (x, y) in new[] { (x0, y0), (x1, y0), (x0, y1), (x1, y1), ((x0 + x1) / 2, (y0 + y1) / 2) })
            Assert.Equal((255, 0, 0), PixelAt(smooth, x, y));
        foreach (var (x, y) in new[] { (x0 - 1, (y0 + y1) / 2), (x1 + 1, (y0 + y1) / 2), ((x0 + x1) / 2, y0 - 1), ((x0 + x1) / 2, y1 + 1) })
            Assert.Equal(PixelAt(aliased, x, y), PixelAt(smooth, x, y));
    }

    private static (int R, int G, int B) PixelAt(PngImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    [Fact]
    public void ASlowlyMovingCameraStaysSharp()
    {
        // The edges scene under a camera drifting a third of a pixel a frame (the Demo's orbit), against the 4×
        // supersampled frame at the same pose: each resample of the history between its texels blurs it, and the blur
        // built up over the history's frames made moving edges 2.2× as far from the reference as still ones. The
        // feedback drops where the fetch falls between texels and the fetch is sharper (TaaEffect.ResampleCut,
        // HistorySharpness): 1.6×. With the history at twice the output resolution (ADR 0304, opt-in): 1.2×.
        const uint frame = 60;
        var at = frame.ToString(CultureInfo.InvariantCulture);
        var supersample = Invariant(HostOptions.CanonicalScale * Supersample);
        var moving = HostRunner.Run("taa-edges-drift", Output("taa-edges-drift"), "--size", Size, "--capture", at, "--aa", "taa", "--hidden");
        var movingSupersampled = HostRunner.Run("taa-edges-drift", Output("taa-edges-drift-2x"), "--size", Size, "--capture", at, "--aa", "taa",
            "--taa-supersampled", "--hidden");
        var movingReference = HostRunner.Run("taa-edges-drift", Output("taa-edges-drift-reference"), "--size", Size, "--capture", at,
            "--aa", "none", "--scale", supersample, "--hidden");
        var still = HostRunner.Run("taa-edges", Output("taa-edges-still"), "--size", Size, "--capture", at, "--aa", "taa", "--hidden");
        var stillReference = HostRunner.Run("taa-edges", Output("taa-edges-still-reference"), "--size", Size, "--capture", at,
            "--aa", "none", "--scale", supersample, "--hidden");
        Gates.AssertValidationClean(moving);
        Gates.AssertValidationClean(movingSupersampled);
        Gates.AssertValidationClean(still);

        var reference = LinearDownsample(Capture(movingReference, frame), Supersample);
        var movingError = MeanError(Capture(moving, frame), reference);
        var supersampledError = MeanError(Capture(movingSupersampled, frame), reference);
        var stillError = MeanError(Capture(still, frame), LinearDownsample(Capture(stillReference, frame), Supersample));
        TestContext.Current.SendDiagnosticMessage(
            $"Against the supersampled frame: moving camera {movingError:F3} (2× history {supersampledError:F3}), still camera {stillError:F3}");
        Assert.True(movingError < 2f * stillError, $"Under a slowly moving camera TAA is {movingError:F3} from the supersampled frame, still {stillError:F3}.");
        Assert.True(supersampledError < 1.3f * stillError,
            $"Under a slowly moving camera TAA with a 2× history is {supersampledError:F3} from the supersampled frame, still {stillError:F3}.");
    }

    [Fact]
    public void AMovingObjectLeavesNoTrail()
    {
        // Self-checked in the scene at each capture: the box's trail is the wall, its centre still red.
        var result = HostRunner.Run("taa-ghost", Output("taa-ghost"), "--capture", "30,60", "--aa", "taa", "--hidden");
        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertMatchesGolden(result, 60);
    }

    [Fact]
    public void AMovingPaneOfGlassLeavesNoTrail()
    {
        // Glass writes no depth or motion vectors: the wall behind it lends it both, and the temporal moments there once
        // kept the glass's colour in the clip box after it moved on (the Demo's glass smeared and shook while orbiting).
        // Its mark in the scene alpha (BlendMode.AlphaMarked) keeps the moments out; self-checked like taa-ghost.
        var result = HostRunner.Run("taa-ghost-glass", Output("taa-ghost-glass"), "--capture", "30,60", "--aa", "taa", "--hidden");
        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
    }

    [Fact]
    public void HistoryResetsOnCutsCameraSwitchesAndResizes()
    {
        var result = HostRunner.Run("taa-ghost", Output("taa-ghost-cuts"), "--count", "1", "--capture", "60", "--aa", "taa",
            "--resize", "300x220@40", "--hidden");
        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
    }

    [Fact]
    public void FoliageInTheWindResolvesWithoutSmearing()
    {
        // Swaying, dithered leaves (and the distant checker floor) at the same moment, with TAA, without anti-aliasing and
        // supersampled 4× without it: if TAA dragged the leaves behind their motion (ghosting, smearing), its frame would
        // be further from the supersampled one than the aliased frame is, not closer. The TAA frame has a golden too.
        const uint frame = 90;
        var at = frame.ToString(CultureInfo.InvariantCulture);
        var taa = HostRunner.Run("taa-foliage", Output("taa-foliage"), "--size", Size, "--capture", at, "--hidden");
        var none = HostRunner.Run("taa-foliage", Output("taa-foliage-none"), "--size", Size, "--capture", at, "--aa", "none", "--hidden");
        var reference = HostRunner.Run("taa-foliage", Output("taa-foliage-reference"), "--size", Size, "--capture", at, "--aa", "none",
            "--scale", Invariant(HostOptions.CanonicalScale * Supersample), "--hidden");
        Gates.AssertValidationClean(taa);
        Gates.AssertValidationClean(none);
        Gates.AssertValidationClean(reference);

        var truth = LinearDownsample(Capture(reference, frame), Supersample);
        var aliased = MeanError(Capture(none, frame), truth);
        var resolved = MeanError(Capture(taa, frame), truth);
        TestContext.Current.SendDiagnosticMessage($"Foliage in the wind against the {Supersample}× supersampled frame: no AA {aliased:F3}, TAA {resolved:F3}");
        Assert.True(resolved < 0.9 * aliased, $"TAA's swaying leaves ({resolved:F3}) are not closer to the supersampled ones than no AA's ({aliased:F3}).");
        Gates.AssertMatchesGolden(taa, frame);
    }

    [Fact]
    public void AStillCameraDoesNotFlicker()
    {
        // Thin strips at a grazing angle flip between cream and navy with the jitter (TaaFlickerScene), all of a 3 × 3
        // neighbourhood at once on some frames. Under a still camera the converged frames must barely change: the clip
        // box also spans the colours the jitter cycle showed (the temporal moments), so it no longer clips the history
        // to one of them every other frame (the Demo's edge-on checkered box top swung by up to 195 of 255).
        const int first = 60, count = 9;
        var frames = string.Join(",", Enumerable.Range(first, count));
        var result = HostRunner.Run("taa-flicker", Output("taa-flicker"), "--size", Size, "--capture", frames, "--hidden");
        Gates.AssertValidationClean(result);

        var images = Enumerable.Range(first, count).Select(f => Capture(result, (uint)f)).ToArray();
        int flickering = 0, worst = 0;
        for (var i = 0; i < images[0].Pixels.Length; i += 4)
        {
            var change = 0;
            for (var f = 1; f < count; f++)
            {
                for (var c = 0; c < 3; c++)
                    change = Math.Max(change, Math.Abs(images[f].Pixels[i + c] - images[f - 1].Pixels[i + c]));
            }

            worst = Math.Max(worst, change);
            flickering += change > FlickerThreshold ? 1 : 0;
        }

        var pixels = images[0].Pixels.Length / 4;
        TestContext.Current.SendDiagnosticMessage($"Still camera: {flickering} of {pixels} pixels change by more than {FlickerThreshold} between frames, worst {worst}");
        Assert.True(flickering <= pixels / 1000, $"{flickering} of {pixels} pixels flicker by more than {FlickerThreshold} under a still camera (worst {worst}).");
    }

    private const int FlickerThreshold = 24;

    [Fact]
    public void GlassUnderAStillCameraDoesNotFlicker()
    {
        // TaaFlickerScene with a pane of glass over the middle of the strips (#293). Glass writes its own depth and motion
        // vectors before the resolve, so the strips through it and the pane's edges keep the temporal moments; with only
        // the scene alpha's mark they had none there and flickered (the Demo's glass block over the checker pillar swung by
        // 49 of 255 a frame).
        const int first = 60, count = 9;
        var frames = string.Join(",", Enumerable.Range(first, count));
        var result = HostRunner.Run("taa-flicker-glass", Output("taa-flicker-glass"), "--size", Size, "--capture", frames, "--hidden");
        Gates.AssertValidationClean(result);

        var flickering = Flickering(Enumerable.Range(first, count).Select(f => Capture(result, (uint)f)).ToArray(), out var worst);
        var pixels = Capture(result, first).Pixels.Length / 4;
        TestContext.Current.SendDiagnosticMessage($"Glass, still camera: {flickering} of {pixels} pixels change by more than {FlickerThreshold} between frames, worst {worst}");
        Assert.True(flickering <= pixels / 1000, $"{flickering} of {pixels} pixels flicker by more than {FlickerThreshold} under glass and a still camera (worst {worst}).");
    }

    [Fact]
    public void LeavingAGlassSceneForOneWithoutGeometryDrawsNoFreedGlass()
    {
        // The new scene prepares no mesh draws: TAA's glass depth and velocity pass once drew the last frame's, whose pane
        // the scene change had freed (a null descriptor set, then a NullReferenceException in MeshRenderer.BindMesh).
        var result = HostRunner.Run("taa-glass-scene-change", Output("taa-glass-scene-change"), "--size", Size, "--capture", "20", "--hidden");
        Gates.AssertValidationClean(result);
        Assert.NotNull(Capture(result, 20));
    }

    // Pixels whose colour changes by more than FlickerThreshold between any two consecutive frames.
    private static int Flickering(PngImage[] images, out int worst)
    {
        int flickering = 0;
        worst = 0;
        for (var i = 0; i < images[0].Pixels.Length; i += 4)
        {
            var change = 0;
            for (var f = 1; f < images.Length; f++)
            {
                for (var c = 0; c < 3; c++)
                    change = Math.Max(change, Math.Abs(images[f].Pixels[i + c] - images[f - 1].Pixels[i + c]));
            }

            worst = Math.Max(worst, change);
            flickering += change > FlickerThreshold ? 1 : 0;
        }

        return flickering;
    }

    [Fact]
    public void TaaAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("taa-ghost", Output("taa-alloc"), "--aa", "taa", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"TAA allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    // Each output pixel the mean of its factor × factor block in linear light (the captures are sRGB-encoded): what a
    // supersampled renderer resolves to, and what TAA's linear HDR history converges to.
    internal static PngImage LinearDownsample(PngImage image, int factor)
    {
        int width = image.Width / factor, height = image.Height / factor;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var sum = 0f;
                    for (var j = 0; j < factor; j++)
                        for (var i = 0; i < factor; i++)
                            sum += SrgbToLinear(image.Pixels[((y * factor + j) * image.Width + x * factor + i) * 4 + c] / 255f);
                    pixels[(y * width + x) * 4 + c] = (byte)Math.Round(LinearToSrgb(sum / (factor * factor)) * 255f);
                }

                pixels[(y * width + x) * 4 + 3] = 255;
            }
        }

        return new PngImage(width, height, pixels);
    }

    private static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float LinearToSrgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;

    // Mean absolute difference per colour channel (0–255).
    private static double MeanError(PngImage a, PngImage b)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        long sum = 0;
        for (var i = 0; i < a.Pixels.Length; i += 4)
            for (var c = 0; c < 3; c++)
                sum += Math.Abs(a.Pixels[i + c] - b.Pixels[i + c]);
        return sum / (3.0 * a.Width * a.Height);
    }

}
