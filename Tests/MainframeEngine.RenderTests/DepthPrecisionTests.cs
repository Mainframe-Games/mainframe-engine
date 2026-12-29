using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>ADR 0288: reversed depth keeps distant layered surfaces apart.</summary>
public class DepthPrecisionTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void ReversedDepthResolvesDistantLayers()
    {
        var result = HostRunner.Run("depth-precision", Output("depth-precision"), "--capture", "4", "--hidden");
        Gates.AssertValidationClean(result);
        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == 4).Path);

        // The panel's half extents on screen, as fractions of the half height (the lens is vertical): 20 m tall, and
        // 20 m · cos 50° wide, 1.5 km away through a 2° half angle. Count inside 60 % of them, clear of the edges.
        var tanHalf = MathF.Tan(DepthPrecisionScene.Fov / 2f * MathF.PI / 180f);
        var half = DepthPrecisionScene.PanelSize / 2f / DepthPrecisionScene.Distance / tanHalf;
        var halfY = 0.6f * half * image.Height / 2f;
        var halfX = 0.6f * half * MathF.Cos(DepthPrecisionScene.Turn * MathF.PI / 180f) * image.Height / 2f;
        int cx = image.Width / 2, cy = image.Height / 2, wall = 0, panel = 0;
        for (var y = (int)(cy - halfY); y <= (int)(cy + halfY); y++)
        {
            for (var x = (int)(cx - halfX); x <= (int)(cx + halfX); x++)
            {
                var i = (y * image.Width + x) * 4;
                int r = image.Pixels[i], g = image.Pixels[i + 1];
                if (r > g + 40)
                    wall++;
                else if (g > r + 40)
                    panel++;
            }
        }

        Assert.True(wall + panel > 100, $"only {wall + panel} wall or panel pixels in the panel's rectangle: the scene is not where the test looks");
        Assert.True(wall == 0, $"{wall} of {wall + panel} pixels inside the panel show the wall 2 cm behind it (depth precision at 1.5 km)");
    }

    [Fact]
    public void WhatIsHundredsOfKilometresAwayIsSortedAndHoldsStillUnderTaa()
    {
        var result = HostRunner.Run("far-horizon", Output("far-horizon"), "--size", "160x120", "--capture", "40,41,42", "--aa", "taa", "--hidden");
        Gates.AssertValidationClean(result);
        var images = result.Captures.OrderBy(c => c.Frame).Select(c => Png.ReadRgba8(c.Path)).ToArray();

        // The middle bar crosses the middle of the view, the wall fills the rest.
        var (width, height) = (images[0].Width, images[0].Height);
        var middle = ((height / 2 * width) + (width / 2)) * 4;
        Assert.True(images[0].Pixels[middle + 1] > images[0].Pixels[middle] + 40, "the bar at 200 km is not in front of the wall at 400 km");
        var corner = ((3 * width) + 3) * 4;
        Assert.True(images[0].Pixels[corner] > images[0].Pixels[corner + 1] + 40, "the wall at 400 km is missing");

        // Without a history each frame shows its own jitter along the edges.
        var largest = 0;
        for (var frame = 1; frame < images.Length; frame++)
        {
            for (var i = 0; i < images[0].Pixels.Length; i++)
                largest = Math.Max(largest, Math.Abs(images[frame].Pixels[i] - images[frame - 1].Pixels[i]));
        }

        TestContext.Current.SendDiagnosticMessage($"Largest change between two frames: {largest}");
        Assert.True(largest < 24, $"pixels change by up to {largest} from frame to frame");
    }
}
