using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>Views into a texture that entities have drawn (ADR 0399). Those with a world of their own are compared with nodes in <see cref="EntityLightingTests"/> (<c>viewport-material</c>).</summary>
public class OffscreenViewsTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static PngImage Render(int count, int frame)
    {
        var result = HostRunner.Run("offscreen-views", Output($"offscreen-views-{count}"), "--count", count.ToString(CultureInfo.InvariantCulture),
            "--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden");
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }

    [Fact]
    public void AnotherLookAtTheWorldIsWhatTheWindowWouldShow()
    {
        var window = Render(count: 0, frame: 20);
        var view = Render(count: 1, frame: 20);
        // Through a texture of 8 bits and the blending of the canvas.
        var result = ImageComparison.Compare(window, view, channelTolerance: 2);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{result.DifferingPixels} pixels differ from the window's");
    }

    [Fact]
    public void MapsAndItemsAreInTheirCorners()
    {
        var image = Render(count: 2, frame: 20);
        Assert.Equal((26, 26, 26), PixelAt(image, 8, 8)); // the map's ground, which nothing is on
        var (r, g, b) = PixelAt(image, 24, 30); // its red mark, left of the middle
        Assert.True(r > 240 && g < 10 && b < 10, $"the mark on the map is ({r}, {g}, {b})");
        (r, g, b) = PixelAt(image, 56, 30); // the group on it, half through which the ground is seen
        Assert.True(b is > 120 and < 160 && r < 30, $"the group on the map is ({r}, {g}, {b})");
        Assert.True(PixelAt(image, 266, 155) is var (sr, sg, sb) && sb > sr + 40 && sb > sg, "the character of the item is blue"); // on nothing: the floor of the room is beside it
        Assert.Equal(PixelAt(image, 200, 220), PixelAt(image, 222, 220));
    }

    [Fact]
    public void ViewsAllocateNothingPerFrame()
    {
        const int warmup = 60, measured = 90;
        var result = HostRunner.Run("offscreen-views", Output("offscreen-views-alloc"), "--count", "2", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertValidationClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    private static (int R, int G, int B) PixelAt(PngImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }
}
