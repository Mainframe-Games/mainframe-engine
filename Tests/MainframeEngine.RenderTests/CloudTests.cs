using System.Numerics;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>Shared shots and pixel helpers of the cloud tests (ADR 0297; the <c>clouds</c> scene's variants).</summary>
internal static class CloudShots
{
    // Golden variants get their own frames, so their goldens have different names; the rest capture frame 20.
    public const uint NoonFrame = 10, SunsetFrame = 11, NightFrame = 12, Frame = 20;

    private static readonly Dictionary<(string Scene, int Count, bool NoShadows), Lazy<HostResult>> s_shots = [];

    public static uint FrameOf(int count) => count switch { 0 => NoonFrame, 1 => SunsetFrame, 2 => NightFrame, _ => Frame };

    /// <summary>The <paramref name="scene"/> (clouds or clouds-volumetric) variant <paramref name="count"/>, run once per test run.</summary>
    public static HostResult Shot(string scene, int count, bool noShadows = false)
    {
        Lazy<HostResult> lazy;
        lock (s_shots)
        {
            if (!s_shots.TryGetValue((scene, count, noShadows), out lazy!))
            {
                var name = $"{scene}-{count}{(noShadows ? "-no-shadows" : "")}";
                var frame = FrameOf(count);
                string[] args = noShadows
                    ? ["--capture", $"{frame}", "--count", $"{count}", "--hidden", "--no-shadows"]
                    : ["--capture", $"{frame}", "--count", $"{count}", "--hidden"];
                lazy = new Lazy<HostResult>(() => HostRunner.Run(scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name), args));
                s_shots[(scene, count, noShadows)] = lazy;
            }
        }

        return lazy.Value;
    }

    public static PngImage Image(string scene, int count) =>
        Png.ReadRgba8(Shot(scene, count).Captures.Single(c => c.Frame == FrameOf(count)).Path);

    public static Vector3 Linear(PngImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return new Vector3(ToLinear(image.Pixels[i]), ToLinear(image.Pixels[i + 1]), ToLinear(image.Pixels[i + 2]));
    }

    public static float ToLinear(byte c)
    {
        var v = c / 255f;
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }

    public static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    public static float Saturation(Vector3 c)
    {
        var max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        var min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        return max > 1e-6f ? (max - min) / max : 0f;
    }

    /// <summary>Mean linear colour over a rectangle in fractions of the image.</summary>
    public static Vector3 Mean(PngImage image, float x0, float x1, float y0, float y1)
    {
        var sum = Vector3.Zero;
        var n = 0;
        for (var y = (int)(y0 * image.Height); y < (int)(y1 * image.Height); y++)
            for (var x = (int)(x0 * image.Width); x < (int)(x1 * image.Width); x++)
            {
                sum += Linear(image, x, y);
                n++;
            }

        return sum / Math.Max(n, 1);
    }

    /// <summary>Mean linear colour over the pixels where <paramref name="mask"/> is set.</summary>
    public static Vector3 Mean(PngImage image, bool[] mask)
    {
        var sum = Vector3.Zero;
        var n = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (!mask[i])
                continue;
            sum += Linear(image, i % image.Width, i / image.Width);
            n++;
        }

        return sum / Math.Max(n, 1);
    }

    /// <summary>
    /// The sky pixels (the upper <paramref name="rows"/> of the frame) where <paramref name="cloudy"/> differs from
    /// <paramref name="clear"/> by more than <paramref name="threshold"/> in luminance: where the clouds are.
    /// </summary>
    public static bool[] CloudMask(PngImage cloudy, PngImage clear, float rows = 0.45f, float threshold = 0.02f)
    {
        var mask = new bool[cloudy.Width * cloudy.Height];
        for (var y = 0; y < (int)(rows * cloudy.Height); y++)
            for (var x = 0; x < cloudy.Width; x++)
                mask[y * cloudy.Width + x] = MathF.Abs(Luminance(Linear(cloudy, x, y)) - Luminance(Linear(clear, x, y))) > threshold;
        return mask;
    }

    public static int Count(bool[] mask) => mask.Count(b => b);

    /// <summary>
    /// How much the quarter-resolution march's texel grid shows in the upper <paramref name="rows"/> of an image the scene
    /// was rendered into at its own size: the luminance's second differences along rows and columns, summed by pixel phase
    /// modulo 4. A 4 × bilinear upsample bends only between pixels 4k + 1 and 4k + 2 (its texel centres), so its edges put
    /// their curvature at phases 1 and 2; a 2 × upsample and the clouds themselves spread it over all four. Returns
    /// (phases 1 + 2 − phases 0 + 3) / all: about 0 without the grid, towards 1 with it.
    /// </summary>
    public static double MarchGridShare(PngImage image, float rows)
    {
        var width = image.Width;
        var height = (int)(rows * image.Height);
        float L(int x, int y)
        {
            var i = (y * width + x) * 4;
            return 0.2126f * image.Pixels[i] + 0.7152f * image.Pixels[i + 1] + 0.0722f * image.Pixels[i + 2];
        }

        Span<double> phase = stackalloc double[4];
        for (var y = 1; y < height - 1; y++)
            for (var x = 1; x < width - 1; x++)
            {
                var c = 2f * L(x, y);
                phase[x & 3] += Math.Abs(L(x - 1, y) - c + L(x + 1, y));
                phase[y & 3] += Math.Abs(L(x, y - 1) - c + L(x, y + 1));
            }

        var all = phase[0] + phase[1] + phase[2] + phase[3];
        return all > 0 ? (phase[1] + phase[2] - phase[0] - phase[3]) / all : 0;
    }

    /// <summary>
    /// The percentage of pixels in the upper <paramref name="rows"/> of consecutive frames that differ from the mean of their
    /// neighbouring frames by more than <paramref name="levels"/> (8-bit, any channel): flicker, with smooth motion cancelled.
    /// </summary>
    public static double FlickerPercent(PngImage[] frames, float rows, int levels)
    {
        var width = frames[0].Width;
        var count = (int)(rows * frames[0].Height) * width * 4;
        long flickering = 0, total = 0;
        for (var f = 1; f < frames.Length - 1; f++)
        {
            for (var i = 0; i < count; i += 4)
            {
                var worst = 0;
                for (var c = 0; c < 3; c++)
                    worst = Math.Max(worst, Math.Abs(2 * frames[f].Pixels[i + c] - frames[f - 1].Pixels[i + c] - frames[f + 1].Pixels[i + c]));
                if (worst > 2 * levels)
                    flickering++;
                total++;
            }
        }

        return 100.0 * flickering / total;
    }
}

/// <summary>
/// The Layer tier (ADR 0297): the cloud layer in the physical sky at noon, sunset and night, coverage 0, the layer hidden
/// from above, the capture's re-bakes under drift and a running cloud sky's allocations.
/// </summary>
public class CloudLayerTests
{
    private const string Scene = "clouds";

    [Fact]
    public void NoonSunsetAndMoonlightMatchGoldens()
    {
        var noon = CloudShots.Shot(Scene, 0);
        var sunset = CloudShots.Shot(Scene, 1);
        var night = CloudShots.Shot(Scene, 2);
        Gates.AssertValidationClean(noon);
        Gates.AssertValidationClean(sunset);
        Gates.AssertValidationClean(night);
        Gates.AssertMatchesGolden(noon, CloudShots.NoonFrame);
        Gates.AssertMatchesGolden(sunset, CloudShots.SunsetFrame);
        Gates.AssertMatchesGolden(night, CloudShots.NightFrame);
        CloudColourChecks.Assert(Scene);
    }

    [Fact]
    public void ZeroCoverageMatchesTheClearSky()
    {
        var zero = CloudShots.Image(Scene, 3);
        var off = CloudShots.Image(Scene, 4);
        var comparison = ImageComparison.Compare(off, zero, channelTolerance: 1);
        Assert.True(comparison.DifferingPixels == 0,
            $"coverage 0 differs from the cloudless sky in {comparison.DifferingPixels} pixels (max channel delta {comparison.MaxChannelDelta})");
    }

    [Fact]
    public void LayerTierHidesTheLayerFromAbove()
    {
        var above = CloudShots.Image(Scene, 10);
        var off = CloudShots.Image(Scene, 11);
        // The sky at the top of the frame is the cloudless sky; the ground below keeps its cloud shadows.
        var sky = CloudShots.Mean(above, 0f, 1f, 0f, 0.1f);
        var skyOff = CloudShots.Mean(off, 0f, 1f, 0f, 0.1f);
        Assert.True(Vector3.Distance(sky, skyOff) < 0.005f, $"the sky above the layer shows clouds: {sky} vs {skyOff}");
        var ground = CloudShots.Luminance(CloudShots.Mean(above, 0f, 1f, 0.6f, 1f));
        var groundOff = CloudShots.Luminance(CloudShots.Mean(off, 0f, 1f, 0.6f, 1f));
        TestContext.Current.SendDiagnosticMessage($"ground from above: {ground:F4} with clouds, {groundOff:F4} without");
        Assert.True(ground < groundOff * 0.95f, $"the ground from above has no cloud shadows: {ground:F4} vs {groundOff:F4}");
    }

    [Fact]
    public void DriftRebakesTheCaptureSparingly()
    {
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "clouds-drift"),
            "--count", "13", "--frames", $"{20 + CloudsScene.DriftFrames + 12}", "--hidden");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void RunningCloudSkyAllocatesNothing()
    {
        // Coverage from clear to overcast every 2 s, the wind drifting the layer, a day every 4 s.
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "clouds-alloc"),
            "--count", "12", "--alloc", $"{warmup}:{measured}", "--hidden");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"A running cloud sky allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}

/// <summary>The noon, sunset and night colour checks shared by both tiers.</summary>
internal static class CloudColourChecks
{
    public static void Assert(string scene)
    {
        var noon = CloudShots.Image(scene, 0);
        var sunset = CloudShots.Image(scene, 1);
        var night = CloudShots.Image(scene, 2);
        var clearNoon = CloudShots.Image("clouds", 4);
        var clearNight = CloudShots.Image("clouds", 7);
        var mask = CloudShots.CloudMask(noon, clearNoon);
        var cloudPixels = CloudShots.Count(mask);
        Xunit.Assert.True(cloudPixels > noon.Width * noon.Height / 20, $"only {cloudPixels} sky pixels show clouds at noon");

        var cloud = CloudShots.Mean(noon, mask);
        var sky = CloudShots.Mean(clearNoon, mask);
        var cloudSunset = CloudShots.Mean(sunset, mask);
        var cloudNight = CloudShots.Mean(night, mask);
        var skyNight = CloudShots.Mean(clearNight, mask);
        TestContext.Current.SendDiagnosticMessage(
            $"{scene}: {cloudPixels} cloud pixels; noon cloud {cloud} (sat {CloudShots.Saturation(cloud):F2}) over sky {sky} " +
            $"(sat {CloudShots.Saturation(sky):F2}); sunset {cloudSunset}; night {cloudNight} over the clear night {skyNight}");

        Xunit.Assert.True(CloudShots.Luminance(cloud) > CloudShots.Luminance(sky),
            $"noon clouds ({CloudShots.Luminance(cloud):F4}) are not brighter than the clear sky ({CloudShots.Luminance(sky):F4})");
        Xunit.Assert.True(CloudShots.Saturation(cloud) < CloudShots.Saturation(sky),
            $"noon clouds (saturation {CloudShots.Saturation(cloud):F2}) are not whiter than the sky ({CloudShots.Saturation(sky):F2})");
        var noonWarmth = cloud.X / cloud.Z;
        var sunsetWarmth = cloudSunset.X / MathF.Max(cloudSunset.Z, 1e-5f);
        Xunit.Assert.True(sunsetWarmth > 1.5f * noonWarmth, $"sunset clouds' R/B {sunsetWarmth:F2} is not 1.5 × noon's {noonWarmth:F2}");
        Xunit.Assert.True(CloudShots.Luminance(cloudNight) > CloudShots.Luminance(skyNight),
            $"moonlit clouds ({CloudShots.Luminance(cloudNight):F5}) are not brighter than the clear night sky ({CloudShots.Luminance(skyNight):F5})");
        Xunit.Assert.True(CloudShots.Luminance(cloudNight) < CloudShots.Luminance(cloud) / 4f,
            $"night clouds ({CloudShots.Luminance(cloudNight):F4}) are not under a quarter of noon's ({CloudShots.Luminance(cloud):F4})");
    }
}

/// <summary>
/// Cloud shadows (ADR 0297): their own factor on every directional light, with or without shadow maps, on the moon, in
/// the volumetric fog, and the same as <see cref="CloudField"/> on the CPU.
/// </summary>
public class CloudShadowTests
{
    private const string Scene = "clouds";

    // The sunlit ground in front of the camera, left of the box.
    private static float Ground(PngImage image) => CloudShots.Luminance(CloudShots.Mean(image, 0.05f, 0.35f, 0.8f, 0.98f));

    [Fact]
    public void OvercastDimsTheSunAndTheAmbient()
    {
        var overcast = CloudShots.Image(Scene, 5);
        var clear = CloudShots.Image(Scene, 3);
        var groundOvercast = Ground(overcast);
        var groundClear = Ground(clear);
        // The box's east face, towards the camera: in shade at noon, lit by the sky.
        var shadeOvercast = CloudShots.Mean(overcast, 0.47f, 0.53f, 0.52f, 0.58f);
        var shadeClear = CloudShots.Mean(clear, 0.47f, 0.53f, 0.52f, 0.58f);
        TestContext.Current.SendDiagnosticMessage(
            $"ground {groundOvercast:F4} overcast vs {groundClear:F4} clear; box shade {shadeOvercast} (sat {CloudShots.Saturation(shadeOvercast):F3}) " +
            $"vs {shadeClear} (sat {CloudShots.Saturation(shadeClear):F3})");
        Assert.True(groundOvercast < 0.15f * groundClear, $"overcast ground {groundOvercast:F4} is not under 15 % of the clear {groundClear:F4}");
        Assert.True(CloudShots.Saturation(shadeOvercast) < CloudShots.Saturation(shadeClear),
            "the box's shaded side is not greyer under the overcast (the capture did not take the clouds)");
    }

    [Fact]
    public void AppliesWithoutShadowMaps()
    {
        var overcast = CloudShots.Image(Scene, 15);
        var clear = CloudShots.Image(Scene, 3);
        Assert.True(Ground(overcast) < 0.5f * Ground(clear),
            $"without shadow maps the overcast ground ({Ground(overcast):F4}) is not shadowed (clear {Ground(clear):F4})");
    }

    [Fact]
    public void MoonlightIsShadowed()
    {
        var overcast = CloudShots.Image(Scene, 6);
        var clear = CloudShots.Image(Scene, 7);
        TestContext.Current.SendDiagnosticMessage($"moonlit ground {Ground(overcast):F5} overcast vs {Ground(clear):F5} clear");
        Assert.True(Ground(overcast) < Ground(clear), "the overcast does not shadow the moonlit ground");
    }

    [Fact]
    public void VolumetricFogTakesTheCloudShadow()
    {
        // The fog's own light: the fog variants put a black wall across these rows.
        float Added(int fog) => CloudShots.Luminance(CloudShots.Mean(CloudShots.Image(Scene, fog), 0f, 1f, 0.55f, 0.75f));
        var overcast = Added(8);
        var clear = Added(9);
        TestContext.Current.SendDiagnosticMessage($"fog adds {overcast:F4} overcast, {clear:F4} clear");
        Assert.True(clear > 0.01f, $"the clear fog adds no light ({clear:F4})");
        Assert.True(overcast < 0.25f * clear, $"the fog under the overcast still scatters the sun: {overcast:F4} vs {clear:F4}");
    }

    [Fact]
    public void ShaderMatchesCloudField()
    {
        var result = CloudShots.Shot(Scene, 14);
        Gates.AssertValidationClean(result);
        var image = CloudShots.Image(Scene, 14);
        var rows = new CloudFrameData(
            new Vector4(1500f, 1500f, 0.5f, 0.02f),
            new Vector4(CloudField.WrapOffset(CloudsScene.Offset, CloudsScene.TopDownScale), 1f / CloudsScene.TopDownScale, 1f),
            Vector4.Zero, Vector4.UnitY, Vector4.Zero, Vector4.UnitY);
        var tanHalf = MathF.Tan(float.DegreesToRadians(CloudsScene.TopDownFov) * 0.5f);
        var aspect = (float)image.Width / image.Height;
        int worst = 0, compared = 0, shadowed = 0;
        for (var py = 4; py < image.Height; py += 7)
        {
            for (var px = 4; px < image.Width; px += 7)
            {
                var ndcX = (px + 0.5f) / image.Width * 2f - 1f;
                var ndcY = 1f - (py + 0.5f) / image.Height * 2f;
                var world = new Vector3(ndcX * tanHalf * aspect * CloudsScene.TopDownHeight, 0f, -ndcY * tanHalf * CloudsScene.TopDownHeight);
                var shadow = CloudField.Shadow(rows, world, Vector3.UnitY);
                var expected = (int)MathF.Round(ToSrgb(shadow) * 255f);
                var actual = image.Pixels[(py * image.Width + px) * 4 + 1];
                worst = Math.Max(worst, Math.Abs(actual - expected));
                compared++;
                if (shadow < 0.9f)
                    shadowed++;
            }
        }

        TestContext.Current.SendDiagnosticMessage($"{compared} pixels, {shadowed} shadowed, worst difference {worst} codes");
        Assert.True(shadowed > compared / 10 && shadowed < compared * 9 / 10, $"{shadowed} of {compared} pixels are shadowed: no cloud edges in the frame");
        Assert.True(worst <= 2, $"the shader's cloud shadow differs from CloudField by up to {worst} codes");
    }

    [Fact]
    public void ShadowEdgesDoNotPivotOnTheScaleGrid()
    {
        // Issue #299: a value noise on aligned lattices was flat at every point of the scale grid (all its octaves'
        // vertices), so a gap between clouds could have two straight sides meeting there. Top-down, sun overhead, white
        // ground: the frame is the shadow. Its slope at the grid's points is compared with its slope everywhere.
        var result = CloudShots.Shot(Scene, 21);
        Gates.AssertValidationClean(result);
        var image = CloudShots.Image(Scene, 21);
        var offset = CloudField.WrapOffset(CloudsScene.Offset, CloudsScene.LatticeScale);
        var tanHalf = MathF.Tan(float.DegreesToRadians(CloudsScene.TopDownFov) * 0.5f);
        var aspect = (float)image.Width / image.Height;
        var metresPerPixel = 2f * tanHalf * CloudsScene.TopDownHeight / image.Height;
        float Slope(int x, int y) => MathF.Abs(Shadow(x + 1, y) - Shadow(x - 1, y)) + MathF.Abs(Shadow(x, y + 1) - Shadow(x, y - 1));
        float Shadow(int x, int y) => CloudShots.ToLinear(image.Pixels[(y * image.Width + x) * 4 + 1]);

        double everywhere = 0;
        var pixels = 0;
        for (var y = 2; y < image.Height - 2; y++)
            for (var x = 2; x < image.Width - 2; x++)
            {
                everywhere += Slope(x, y);
                pixels++;
            }

        double onGrid = 0;
        var points = 0;
        var halfWidth = tanHalf * aspect * CloudsScene.TopDownHeight;
        var halfHeight = tanHalf * CloudsScene.TopDownHeight;
        for (var k = MathF.Ceiling((-halfWidth - offset.X) / CloudsScene.LatticeScale); offset.X + k * CloudsScene.LatticeScale < halfWidth; k++)
            for (var j = MathF.Ceiling((-halfHeight - offset.Y) / CloudsScene.LatticeScale); offset.Y + j * CloudsScene.LatticeScale < halfHeight; j++)
            {
                // World (x, z) → pixel: the camera looks down −Y with −Z up the frame.
                var x = (int)MathF.Round((offset.X + k * CloudsScene.LatticeScale + halfWidth) / metresPerPixel - 0.5f);
                var y = (int)MathF.Round((offset.Y + j * CloudsScene.LatticeScale + halfHeight) / metresPerPixel - 0.5f);
                if (x < 2 || y < 2 || x >= image.Width - 2 || y >= image.Height - 2)
                    continue;
                onGrid += Slope(x, y);
                points++;
            }

        var ratio = onGrid / points / (everywhere / pixels);
        TestContext.Current.SendDiagnosticMessage($"{points} grid points: their slope is {ratio:F3} × the mean slope");
        Assert.True(points > 200, $"only {points} grid points in the frame");
        Assert.True(ratio > 0.4, $"the shadow is flat at the scale grid's points ({ratio:F3} × the mean slope): its edges pivot there");
    }

    private static float ToSrgb(float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        return v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
    }
}

/// <summary>
/// The Volumetric tier (ADR 0297): the march at noon, sunset and night, the layer from above and inside, the same field
/// and shadows as the Layer tier, still frames converging and a running cloud sky's allocations.
/// </summary>
public class VolumetricCloudsTests
{
    private const string Scene = "clouds-volumetric";

    [Fact]
    public void NoonSunsetAndMoonlightMatchGoldens()
    {
        var noon = CloudShots.Shot(Scene, 0);
        var sunset = CloudShots.Shot(Scene, 1);
        var night = CloudShots.Shot(Scene, 2);
        Gates.AssertValidationClean(noon);
        Gates.AssertValidationClean(sunset);
        Gates.AssertValidationClean(night);
        Gates.AssertMatchesGolden(noon, CloudShots.NoonFrame);
        Gates.AssertMatchesGolden(sunset, CloudShots.SunsetFrame);
        Gates.AssertMatchesGolden(night, CloudShots.NightFrame);
        CloudColourChecks.Assert(Scene);
    }

    [Fact]
    public void AboveTheLayerTheCloudsCoverTheGround()
    {
        // The Layer tier hides the layer from above, leaving its shadows on the ground; the march draws the sunlit tops
        // over them.
        var volumetric = CloudShots.Image(Scene, 10);
        var layer = CloudShots.Image("clouds", 10);
        Gates.AssertValidationClean(CloudShots.Shot(Scene, 10));
        var tops = CloudShots.Luminance(CloudShots.Mean(volumetric, 0f, 1f, 0.4f, 1f));
        var shadowed = CloudShots.Luminance(CloudShots.Mean(layer, 0f, 1f, 0.4f, 1f));
        TestContext.Current.SendDiagnosticMessage($"below the horizon from above: {tops:F4} volumetric, {shadowed:F4} layer");
        Assert.True(tops > shadowed * 1.5f, $"the layer seen from above ({tops:F4}) is not brighter than its shadowed ground ({shadowed:F4})");
    }

    [Fact]
    public void InsideTheLayerTheViewIsWhite()
    {
        // Around the horizon, inside the layer, the view is cloud: grey-white where the clear sky is blue.
        var view = CloudShots.Mean(CloudShots.Image(Scene, 16), 0f, 1f, 0.4f, 0.6f);
        var clearSky = CloudShots.Mean(CloudShots.Image("clouds", 4), 0f, 1f, 0.4f, 0.6f);
        Gates.AssertValidationClean(CloudShots.Shot(Scene, 16));
        TestContext.Current.SendDiagnosticMessage($"inside: {view} (sat {CloudShots.Saturation(view):F2}); clear sky {clearSky}");
        Assert.True(CloudShots.Saturation(view) < 0.5f * CloudShots.Saturation(clearSky),
            $"inside the layer the view (saturation {CloudShots.Saturation(view):F2}) is not whiter than the clear sky ({CloudShots.Saturation(clearSky):F2})");
    }

    [Fact]
    public void TheTiersShareTheFieldAndTheShadows()
    {
        // Straight down from 1000 m the clouds are out of view: only their shadows show, the same in both tiers.
        var layer = CloudShots.Image("clouds", 14);
        var volumetric = CloudShots.Image(Scene, 14);
        var shadows = ImageComparison.Compare(layer, volumetric, channelTolerance: 2);
        Assert.True(shadows.DifferingPixels == 0,
            $"the tiers' cloud shadows differ in {shadows.DifferingPixels} pixels (max channel delta {shadows.MaxChannelDelta})");

        // In the sky the clouds sit over the same places: the cloud masks mostly overlap.
        var clear = CloudShots.Image("clouds", 4);
        var a = CloudShots.CloudMask(CloudShots.Image("clouds", 0), clear);
        var b = CloudShots.CloudMask(CloudShots.Image(Scene, 0), clear);
        var both = a.Zip(b, (x, y) => x && y).Count(z => z);
        var either = a.Zip(b, (x, y) => x || y).Count(z => z);
        var overlap = both / (float)Math.Max(either, 1);
        TestContext.Current.SendDiagnosticMessage($"cloud masks: layer {CloudShots.Count(a)}, volumetric {CloudShots.Count(b)}, overlap {overlap:F2}");
        Assert.True(overlap > 0.5f, $"the tiers' clouds overlap only {overlap:F2} of the sky they cover");
    }

    [Fact]
    public void TheMarchGridDoesNotShow()
    {
        // Issue #297: small low cumulus from 150 m, still, without TAA. When the temporal pass averaged each quarter-resolution
        // texel's footprint and the composite upsampled that 4 ×, the cloud edges were stepped blocks of the march's texels.
        // The history now holds the samples at their points, at half resolution.
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "clouds-volumetric-grid"),
            "--capture", "120", "--count", "20", "--aa", "none", "--size", "640x360", "--scale", "1", "--hidden");
        Gates.AssertValidationClean(result);
        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == 120).Path);
        var share = CloudShots.MarchGridShare(image, rows: 0.3f);
        TestContext.Current.SendDiagnosticMessage($"the march grid's share of the clouds' edges: {share:F3}");
        Assert.True(share < GridShareLimit, $"the march's texel grid shows in the clouds: {share:F3} of their edges' curvature sits on it");
    }

    /// <summary>The <see cref="TheMarchGridDoesNotShow"/> limit.</summary>
    private const double GridShareLimit = 0.1;

    [Fact]
    public void StillFramesConverge()
    {
        // The march jitters its start every frame; the temporal pass settles a still view.
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "clouds-volumetric-converge"),
            "--capture", "40,41", "--count", "0", "--hidden");
        Gates.AssertValidationClean(result);
        var first = Png.ReadRgba8(result.Captures.Single(c => c.Frame == 40).Path);
        var second = Png.ReadRgba8(result.Captures.Single(c => c.Frame == 41).Path);
        var change = ImageComparison.Compare(first, second, channelTolerance: 6);
        Assert.True(change.DifferingPercent < 0.5, $"a still view still changes in {change.DifferingPercent:F2}% of pixels after 40 frames");
    }

    [Theory]
    [InlineData(18)] // still
    [InlineData(19)] // panning 2°/s under a 40 m/s wind (the Demo's sky)
    public void DistantCloudsHoldSteady(int count)
    {
        // The Demo's clouds down to the horizon, without TAA, which would hide the clouds' own flicker: each frame against
        // the mean of its neighbours, so smooth motion cancels and flicker stays. Before each texel's ray moved over its
        // footprint (and the clouds had a temporal pass of their own) 2.7 % of this sky flickered by more than 3 levels.
        uint[] frames = [60, 61, 62, 63, 64, 65, 66, 67];
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, $"clouds-volumetric-steady-{count}"),
            "--capture", string.Join(",", frames), "--count", $"{count}", "--aa", "none", "--hidden");
        Gates.AssertValidationClean(result);
        var images = frames.Select(f => Png.ReadRgba8(result.Captures.Single(c => c.Frame == f).Path)).ToArray();
        var percent = CloudShots.FlickerPercent(images, rows: 0.5f, levels: 3);
        TestContext.Current.SendDiagnosticMessage($"variant {count}: {percent:F2}% of the sky flickers by more than 3 levels");
        Assert.True(percent < 0.6, $"the distant clouds flicker: {percent:F2}% of the sky changes by more than 3 levels against its neighbouring frames");
    }

    [Fact]
    public void RunningVolumetricCloudsAllocateNothing()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run(Scene, Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "clouds-volumetric-alloc"),
            "--count", "12", "--alloc", $"{warmup}:{measured}", "--hidden");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Volumetric clouds allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
