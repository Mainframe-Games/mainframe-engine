using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0171: volumetric fog. A beam of sunlight through a hole in a roof stands in the shadowed fog (self-checked and a
/// golden); still frames are stable once the history has built up and do not flicker; a swinging camera allocates nothing
/// per frame. #310: a start height for a high camera. #486: the analytic fog's light in the march keeps the night haze.
/// </summary>
public class VolumetricFogTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static PngImage Capture(HostResult result, uint frame) => Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);

    [Fact]
    public void ABeamOfSunlightStandsInTheShadowedFog()
    {
        var on = HostRunner.Run("volumetric-fog", Output("volumetric-fog"), "--capture", "30", "--hidden");
        var off = HostRunner.Run("volumetric-fog", Output("volumetric-fog-off"), "--capture", "30", "--count", "1", "--hidden");

        Gates.AssertValidationClean(on);
        Gates.AssertValidationClean(off);
        Gates.AssertMatchesGolden(on, 30);

        // A row through the middle of the beam: rays that stay under the roof over the fog's whole length. The beam (the
        // row's brightest pixels) must stand well above the fog to either side, which only the sky's ambient light reaches.
        var fog = RowProfile(Capture(on, 30), 0.5f);
        var none = RowProfile(Capture(off, 30), 0.5f);
        TestContext.Current.SendDiagnosticMessage(
            $"Volumetric fog: beam {fog.Peak:F1} at {fog.PeakAt:F2} of the width, shadowed fog {fog.Edges:F1}; without: {none.Peak:F1} / {none.Edges:F1}");
        Assert.InRange(fog.PeakAt, 0.35f, 0.7f); // the beam leans in from the hole, near the middle
        Assert.True(fog.Peak > 3f * fog.Edges && fog.Peak - fog.Edges > 15f,
            $"the beam ({fog.Peak:F1}) does not stand out from the shadowed fog ({fog.Edges:F1})");
        Assert.True(fog.Edges > none.Edges, "the shadowed fog should still scatter some sky light");
        Assert.True(none.Peak - none.Edges < 4f, $"without volumetric fog the air should be dark everywhere ({none.Peak:F1} vs {none.Edges:F1})");
    }

    [Fact]
    public void AtMediumQualityTheBeamStillStandsOut()
    {
        // G8e.3 (ADR 0276): quarter resolution and 12 steps keep the beam's shape: the same checks as High.
        var medium = HostRunner.Run("volumetric-fog", Output("volumetric-fog-medium"), "--capture", "30", "--count", "4", "--hidden");
        Gates.AssertValidationClean(medium);
        Gates.AssertMatchesGolden(medium, 30, goldenFile: "volumetric-fog-medium_frame0030.png");
        var fog = RowProfile(Capture(medium, 30), 0.5f);
        TestContext.Current.SendDiagnosticMessage($"Volumetric fog (Medium): beam {fog.Peak:F1} at {fog.PeakAt:F2} of the width, shadowed fog {fog.Edges:F1}");
        Assert.InRange(fog.PeakAt, 0.35f, 0.7f);
        Assert.True(fog.Peak > 3f * fog.Edges && fog.Peak - fog.Edges > 15f,
            $"the beam ({fog.Peak:F1}) does not stand out from the shadowed fog ({fog.Edges:F1})");
    }

    [Fact]
    public void StillFramesAreStable()
    {
        // The march's noise moves every frame; the temporal reprojection averages it, so a still view barely changes.
        var result = HostRunner.Run("volumetric-fog", Output("volumetric-fog-stable"), "--capture", "30,60,61,62", "--hidden");
        Gates.AssertValidationClean(result);
        var frames = new[] { Capture(result, 60), Capture(result, 61), Capture(result, 62) };
        for (var i = 1; i < frames.Length; i++)
        {
            var (mean, max) = Difference(frames[i - 1], frames[i]);
            TestContext.Current.SendDiagnosticMessage($"Volumetric fog frames {59 + i}→{60 + i}: mean |Δ| {mean:F3}, max {max}");
            Assert.True(mean < 0.25, $"consecutive still frames differ by {mean:F3} on average");
            Assert.True(max <= 16, $"a pixel of consecutive still frames changed by {max}");
        }

        // Converged: frame 60 is close to frame 30.
        var (drift, _) = Difference(Capture(result, 30), frames[0]);
        Assert.True(drift < 0.5, $"the fog kept changing between frames 30 and 60 ({drift:F3})");
    }

    [Theory]
    // Before → after the history was read at the texel centres, moltenvk / lavapipe: High (half resolution) 0.16 / 0.36 %
    // → 0.02 / 0.07 % of pixels over 2 levels; Medium (quarter resolution) 1.03 / 1.41 % → 0.41 / 0.78 % over 3 levels.
    [InlineData(0, 2, 0.12)]
    [InlineData(4, 3, 0.95)]
    public void StillFogDoesNotFlicker(int count, int levels, double maxPercent)
    {
        // Without TAA, which would hide the fog's own flicker: each frame against the mean of its neighbours, so steady
        // fog cancels and flicker stays. "Before" read the history 0.25 (High) / 0.375 (Medium) texel off its centres
        // every frame, so a still view re-blurred and drifted it and the variance clip fought the drift.
        uint[] frames = [60, 61, 62, 63, 64, 65, 66, 67];
        var result = HostRunner.Run("volumetric-fog", Output($"volumetric-fog-flicker-{count}"),
            "--capture", string.Join(",", frames), "--count", $"{count}", "--aa", "none", "--hidden");
        Gates.AssertValidationClean(result);
        var images = frames.Select(f => Capture(result, f)).ToArray();
        var (mean, percent) = Flicker(images, levels);
        TestContext.Current.SendDiagnosticMessage(
            $"Volumetric fog (count {count}): mean flicker {mean:F3} levels, {percent:F2}% of pixels flicker by more than {levels} levels");
        Assert.True(percent < maxPercent,
            $"the still fog flickers: {percent:F2}% of pixels differ by more than {levels} levels from their neighbouring frames' mean");
    }

    [Fact]
    public void ASwingingCameraAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("volumetric-fog", Output("volumetric-fog-alloc"), "--count", "2", "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Volumetric fog with a swinging camera allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void AStrategyCameraMarchesTheHazeNearTheGround()
    {
        // #310: from 1500 m up the march starts where each ray drops below the start height, so its length covers the
        // ground haze; without one it spends it all in the empty air under the camera (the analytic fog is off here).
        var start = HostRunner.Run("volumetric-fog-high", Output("volumetric-fog-high"), "--capture", "30", "--hidden");
        var camera = HostRunner.Run("volumetric-fog-high", Output("volumetric-fog-high-camera"), "--capture", "30", "--count", "1", "--hidden");
        var off = HostRunner.Run("volumetric-fog-high", Output("volumetric-fog-high-off"), "--capture", "30", "--count", "2", "--hidden");

        Gates.AssertValidationClean(start);
        Gates.AssertValidationClean(camera);
        Gates.AssertValidationClean(off);
        Gates.AssertMatchesGolden(start, 30);

        var (haze, _) = Difference(Capture(start, 30), Capture(off, 30));
        var (missed, _) = Difference(Capture(camera, 30), Capture(off, 30));
        TestContext.Current.SendDiagnosticMessage($"Volumetric fog from 1500 m: with a start height {haze:F2} levels from none, from the camera {missed:F2}");
        Assert.True(haze > 8.0, $"with a start height the march should draw the ground haze ({haze:F2} levels from no fog)");
        Assert.True(missed < 1.0, $"from the camera the march should miss the haze ({missed:F2} levels from no fog)");
    }

    [Fact]
    public void WithAnalyticLightTheNightHazeMatchesTheAnalyticFog()
    {
        // #486: 670 m up with a start height, an hour after sunset. The march's own light is the sun and the sky's
        // ambient, almost nothing now, while the analytic fog keeps its colour: the march alone turns the haze black.
        // VolumetricFogAnalyticLight 1 adds the analytic fog's light per step, so the frame matches the analytic fog's.
        // Over an opaque ground (count 1xx; 18:00, no sun or moon), so the surface in the depth buffer ends both fogs.
        var light = HostRunner.Run("volumetric-fog-night", Output("volumetric-fog-night-ground"), "--capture", "30", "--count", "150", "--hidden");
        var analytic = HostRunner.Run("volumetric-fog-night", Output("volumetric-fog-night-ground-analytic"), "--capture", "30", "--count", "151", "--hidden");
        var march = HostRunner.Run("volumetric-fog-night", Output("volumetric-fog-night-ground-march"), "--capture", "30", "--count", "152", "--hidden");
        Gates.AssertValidationClean(light);
        Gates.AssertValidationClean(analytic);
        Gates.AssertValidationClean(march);
        var (matched, worst) = Difference(Capture(light, 30), Capture(analytic, 30));
        var (black, _) = Difference(Capture(march, 30), Capture(analytic, 30));
        TestContext.Current.SendDiagnosticMessage(
            $"Volumetric fog at night: with analytic light {matched:F2} levels from the analytic fog (max {worst}), without {black:F2}");
        Assert.True(matched < 1.5 && worst <= 6, $"with analytic light the night haze is {matched:F2} levels (max {worst}) from the analytic fog's");
        Assert.True(black > 10.0, $"without analytic light the march should lose the night haze ({black:F2} levels from the analytic fog's)");

        // The issue's view over an Ocean3D at 19:00 (the golden). Water writes depth, so the march ends at its surface
        // like the analytic fog: the haze matches the analytic fog's whatever lies under the water, a bed 40 m down
        // (count 0) or 400 m down (count 200). Before, the march ran on through the water column to the bed.
        var sea = HostRunner.Run("volumetric-fog-night", Output("volumetric-fog-night"), "--capture", "30", "--hidden");
        Gates.AssertMatchesGolden(sea, 30);
        AssertSeaMatches(sea, 1, "40 m");
        AssertSeaMatches(HostRunner.Run("volumetric-fog-night", Output("volumetric-fog-night-deep"), "--capture", "30", "--count", "200", "--hidden"), 201, "400 m");
    }

    private static void AssertSeaMatches(HostResult sea, int analyticCount, string bed)
    {
        var analytic = HostRunner.Run("volumetric-fog-night", Output($"volumetric-fog-night-analytic-{analyticCount}"),
            "--capture", "30", "--count", $"{analyticCount}", "--hidden");
        Gates.AssertValidationClean(sea);
        Gates.AssertValidationClean(analytic);
        var (mean, worst) = Difference(Capture(sea, 30), Capture(analytic, 30));
        TestContext.Current.SendDiagnosticMessage(
            $"Volumetric fog over the sea at night (bed {bed} down): {mean:F2} levels from the analytic fog (max {worst})");
        Assert.True(mean < 2.0 && worst <= 8, $"over the sea (bed {bed} down) the night haze is {mean:F2} levels (max {worst}) from the analytic fog's");
    }

    // The mean luminance of five rows around `row` (a fraction of the height), its peak and where it is (fraction of the
    // width), and the mean of the outer eighths.
    private static (float Peak, float PeakAt, float Edges) RowProfile(PngImage image, float row)
    {
        var y0 = (int)(image.Height * row);
        var profile = new float[image.Width];
        for (var y = y0 - 2; y <= y0 + 2; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var i = (y * image.Width + x) * 4;
                profile[x] += (0.2126f * image.Pixels[i] + 0.7152f * image.Pixels[i + 1] + 0.0722f * image.Pixels[i + 2]) / 5f;
            }
        }

        var peak = 0f;
        var at = 0;
        for (var x = 0; x < profile.Length; x++)
        {
            if (profile[x] > peak)
            {
                peak = profile[x];
                at = x;
            }
        }

        var eighth = image.Width / 8;
        var edges = 0f;
        for (var x = 0; x < eighth; x++)
            edges += profile[x] + profile[image.Width - 1 - x];
        return (peak, (float)at / image.Width, edges / (2 * eighth));
    }

    // Flicker over consecutive frames: per pixel and frame (but the first and last), the largest channel's distance from
    // the mean of the neighbouring frames (8-bit levels). Its mean, and the percentage over `levels`.
    private static (double Mean, double Percent) Flicker(PngImage[] frames, int levels)
    {
        long sum = 0, over = 0, total = 0;
        for (var f = 1; f < frames.Length - 1; f++)
        {
            for (var i = 0; i < frames[f].Pixels.Length; i += 4)
            {
                var worst = 0;
                for (var c = 0; c < 3; c++)
                    worst = Math.Max(worst, Math.Abs(2 * frames[f].Pixels[i + c] - frames[f - 1].Pixels[i + c] - frames[f + 1].Pixels[i + c]));
                sum += worst;
                if (worst > 2 * levels)
                    over++;
                total++;
            }
        }

        return (sum / 2.0 / total, 100.0 * over / total);
    }

    private static (double Mean, int Max) Difference(PngImage a, PngImage b)
    {
        long sum = 0;
        var max = 0;
        for (var i = 0; i < a.Pixels.Length; i++)
        {
            if ((i & 3) == 3)
                continue;
            var d = Math.Abs(a.Pixels[i] - b.Pixels[i]);
            sum += d;
            max = Math.Max(max, d);
        }

        return ((double)sum / (a.Pixels.Length / 4 * 3), max);
    }
}
