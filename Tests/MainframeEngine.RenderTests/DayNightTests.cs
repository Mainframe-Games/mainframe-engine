using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// The day/night cycle (<see cref="DayNightCycle"/>) on a physical sky with aerial-perspective fog: noon, sunset and
/// night frames match their goldens, sunset light is warm, night is blue and dark but readable, and a running cycle
/// allocates nothing. One camera looks west for all three shots, so the same ground patch compares across hours.
/// </summary>
public class DayNightTests
{
    // Different frames, so the three goldens have different names.
    private const uint NoonFrame = 10, SunsetFrame = 11, NightFrame = 12;

    private static readonly Lazy<HostResult> Noon = new(() => Shot("day-night-noon", 0, NoonFrame));
    private static readonly Lazy<HostResult> Sunset = new(() => Shot("day-night-sunset", 1, SunsetFrame));
    private static readonly Lazy<HostResult> Night = new(() => Shot("day-night-night", 2, NightFrame));

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static HostResult Shot(string name, int count, uint frame) =>
        HostRunner.Run("day-night", Output(name), "--capture", $"{frame}", "--count", $"{count}", "--hidden");

    private static PngImage Capture(HostResult result, uint frame) => Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);

    [Fact]
    public void NoonSunsetNightMatchGoldens()
    {
        Gates.AssertValidationClean(Noon.Value);
        Gates.AssertValidationClean(Sunset.Value);
        Gates.AssertValidationClean(Night.Value);
        Gates.AssertMatchesGolden(Noon.Value, NoonFrame);
        Gates.AssertMatchesGolden(Sunset.Value, SunsetFrame);
        Gates.AssertMatchesGolden(Night.Value, NightFrame);
    }

    [Fact]
    public void SunsetIsWarmerThanNoon()
    {
        // The same patch of ground at both hours, in the sunset's sun-lit stripe between two box shadows (right of centre,
        // below the sun) and in full sun at noon. A white sunset light would leave it about as neutral as noon.
        var noon = Mean(Capture(Noon.Value, NoonFrame), 0.72f, 0.78f, 0.7f, 0.8f);
        var sunset = Mean(Capture(Sunset.Value, SunsetFrame), 0.72f, 0.78f, 0.7f, 0.8f);
        var noonWarmth = noon.R / noon.B;
        var sunsetWarmth = sunset.R / sunset.B;
        TestContext.Current.SendDiagnosticMessage(
            $"Lit ground R/B: noon {noonWarmth:F2} {noon} luminance {Luminance(noon):F3}, sunset {sunsetWarmth:F2} {sunset} luminance {Luminance(sunset):F3}");
        // Lit, not black: a near-black patch's ratio is mostly 8-bit rounding.
        Assert.True(Luminance(noon) > 0.08f && Luminance(sunset) > 0.08f,
            $"the measured ground is not lit: luminance noon {Luminance(noon):F3}, sunset {Luminance(sunset):F3}");
        Assert.True(sunsetWarmth > noonWarmth * 1.5f, $"sunset ground R/B {sunsetWarmth:F2} is not 1.5 × noon's {noonWarmth:F2}");
    }

    [Fact]
    public void NightIsBlueAndReadable()
    {
        var night = Mean(Capture(Night.Value, NightFrame), 0f, 1f, 0f, 1f);
        var noon = Mean(Capture(Noon.Value, NoonFrame), 0f, 1f, 0f, 1f);
        TestContext.Current.SendDiagnosticMessage($"Mean colour (0..1): night {night} luminance {Luminance(night):F3}, noon {noon} luminance {Luminance(noon):F3}");
        Assert.True(night.B > night.R, $"the night is not blue: {night}");
        Assert.True(Luminance(night) > 0.03f, $"the night is unreadably dark: luminance {Luminance(night):F3}");
        Assert.True(Luminance(night) < Luminance(noon) / 4f,
            $"the night ({Luminance(night):F3}) is not under a quarter of noon's luminance ({Luminance(noon):F3})");
    }

    [Fact]
    public void RunningCycleAllocatesNothing()
    {
        // A day every 2 s: the sun steps every frame, the sky, its capture and the shadow caster change through the day.
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("day-night", Output("day-night-alloc"), "--count", "3", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"A running day/night cycle allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    // Mean sRGB colour (0..1) over a rectangle given in fractions of the width and height.
    private static (float R, float G, float B) Mean(PngImage image, float x0, float x1, float y0, float y1)
    {
        double r = 0, g = 0, b = 0;
        var n = 0;
        for (var y = (int)(y0 * image.Height); y < (int)(y1 * image.Height); y++)
        {
            for (var x = (int)(x0 * image.Width); x < (int)(x1 * image.Width); x++)
            {
                var i = (y * image.Width + x) * 4;
                r += image.Pixels[i];
                g += image.Pixels[i + 1];
                b += image.Pixels[i + 2];
                n++;
            }
        }

        return ((float)(r / n / 255), (float)(g / n / 255), (float)(b / n / 255));
    }

    private static float Luminance((float R, float G, float B) c) => 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
}
