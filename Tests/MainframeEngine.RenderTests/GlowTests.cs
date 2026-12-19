using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>ADR 0124: Godot 4.7's glow and tonemap. Each run is validation-clean; the glow is measured and matches a golden.</summary>
public class GlowTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static PngImage Capture(HostResult result, uint frame) => Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);

    [Fact]
    public void GlowBleedsAroundBrightAreasOnlyAboveTheThreshold()
    {
        var on = HostRunner.Run("glow", Output("glow"), "--capture", "6", "--hidden");
        var off = HostRunner.Run("glow", Output("glow-off"), "--capture", "6", "--count", "1", "--hidden");
        var dim = HostRunner.Run("glow", Output("glow-dim"), "--capture", "6", "--count", "2", "--hidden");

        Gates.AssertValidationClean(on);
        Gates.AssertValidationClean(off);
        Gates.AssertValidationClean(dim);
        Gates.AssertMatchesGolden(on, 6);

        var glow = Capture(on, 6);
        var plain = Capture(off, 6);
        int w = glow.Width, h = glow.Height;

        // Just outside the emitter (centred, about 13% of the height across): brighter with glow.
        var near = (w / 2 + h / 10, h / 2);
        var nearGain = Luminance(glow, near) - Luminance(plain, near);
        // A corner, far from the emitter: unchanged.
        var far = (w / 20, h / 20);
        var farDiff = MathF.Abs(Luminance(glow, far) - Luminance(plain, far));
        TestContext.Current.SendDiagnosticMessage($"Glow gain next to the emitter {nearGain:F1}, far away {farDiff:F1}");
        Assert.True(nearGain > 8f, $"no glow next to the emitter (gain {nearGain})");
        Assert.True(farDiff <= 2f, $"glow reached the far corner ({farDiff})");

        // Below the threshold glow adds nothing: the dim square looks the same with glow on as the bright scene's
        // background does without it, everywhere but the square itself.
        var dimImage = Capture(dim, 6);
        Assert.True(MathF.Abs(Luminance(dimImage, near) - Luminance(plain, near)) <= 2f, "glow below the threshold changed the image");
    }

    [Fact]
    public void PhysicalGlowBloomsEverythingALittleAndHoldsUnderAutoExposure()
    {
        // ADR 0295: the threshold-free bloom under auto exposure, at the default weight 0.04.
        var bloom = HostRunner.Run("glow", Output("glow-physical"), "--capture", "6", "--count", "6", "--hidden");
        var bright = HostRunner.Run("glow", Output("glow-physical-x16"), "--capture", "6", "--count", "7", "--hidden");
        var off = HostRunner.Run("glow", Output("glow-physical-off"), "--capture", "6", "--count", "8", "--hidden");
        var dim = HostRunner.Run("glow", Output("glow-physical-dim"), "--capture", "6", "--count", "9", "--hidden");
        var plainDim = HostRunner.Run("glow", Output("glow-physical-dim-off"), "--capture", "6", "--count", "1", "--hidden");
        Gates.AssertValidationClean(bloom);
        Gates.AssertValidationClean(bright);
        Gates.AssertValidationClean(dim);
        Gates.AssertMatchesGolden(bloom, 6, goldenFile: "glow-physical_frame0006.png");

        var image = Capture(bloom, 6);
        var plain = Capture(off, 6);
        int w = image.Width, h = image.Height;
        var near = (w / 2 + h / 10, h / 2);
        var far = (w / 20, h / 20);
        var centre = (w / 2, h / 2);
        var nearGain = Luminance(image, near) - Luminance(plain, near);
        var farDiff = MathF.Abs(Luminance(image, far) - Luminance(plain, far));
        TestContext.Current.SendDiagnosticMessage($"Physical glow gain next to the emitter {nearGain:F1}, far away {farDiff:F1}");
        Assert.True(nearGain > 3f, $"no bloom next to the emitter (gain {nearGain})");
        // No threshold: every pixel blooms a little, so the far corner moves too (moltenvk 0.9, lavapipe 2.1 sRGB levels).
        Assert.True(farDiff <= 3f, $"the bloom changed the far corner ({farDiff})");

        // The same scene 16 times brighter: auto exposure brings it back, and the bloom with it (no threshold to cross).
        var x16 = Capture(bright, 6);
        foreach (var p in new[] { near, far, centre })
        {
            var diff = MathF.Abs(Luminance(x16, p) - Luminance(image, p));
            TestContext.Current.SendDiagnosticMessage($"× 16 vs × 1 at {p}: {diff:F1}");
            Assert.True(diff <= 2f, $"the bloom changed with the scene's brightness at {p} ({diff})");
        }

        // A mid-bright square (the threshold test's dim one, ~20 × the floor) over a near-black floor: 17 px from its edge
        // the bloom adds about 2 sRGB levels (0.0015 linear), not a visible halo.
        var halo = MathF.Abs(Luminance(Capture(dim, 6), near) - Luminance(Capture(plainDim, 6), near));
        TestContext.Current.SendDiagnosticMessage($"Physical glow next to the dim square {halo:F1}");
        Assert.True(halo <= 3f, $"a mid-bright square got a halo ({halo})");
    }

    [Fact]
    public void PhysicalGlowAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("glow", Output("glow-physical-alloc"), "--count", "6", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"The physical glow allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    private static float Luminance(PngImage image, (int X, int Y) p)
    {
        var i = (p.Y * image.Width + p.X) * 4;
        return 0.2126f * image.Pixels[i] + 0.7152f * image.Pixels[i + 1] + 0.0722f * image.Pixels[i + 2];
    }
}
