using System.Numerics;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// World lines (issue #305, <see cref="WorldLinesScene"/>): <see cref="GizmoDrawList"/> lines with a width in metres are
/// that width in pixels at their distance, stay whole on a floor (near: not sunk into it; far: faint, not dashed), can
/// ignore the view's exposure, and re-adding them every frame allocates nothing.
/// </summary>
public class WorldLinesTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static PngImage Capture(HostResult result, uint frame) => Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);

    [Fact]
    public void MeterLinesKeepTheirWorldWidthStayWholeOnTheFloorAndCanIgnoreExposure()
    {
        var frame = WorldLinesScene.ShotFrame;
        var one = HostRunner.Run("world-lines", Output("world-lines-1"), "--capture", $"{frame}", "--count", "1", "--hidden");
        var high = HostRunner.Run("world-lines", Output("world-lines"), "--capture", $"{frame}", "--hidden");
        Gates.AssertValidationClean(one);
        Gates.AssertValidationClean(high);
        var a = Capture(one, frame);
        var b = Capture(high, frame);
        int w = a.Width, h = a.Height;

        // A post: its coverage-weighted width across the row through its middle.
        var middle = (WorldLinesScene.PostBottom + WorldLinesScene.PostTop) * 0.5f;
        var left = WorldLinesScene.ToPixel(new Vector3(-WorldLinesScene.PostX, middle, -WorldLinesScene.PostDistance), w, h);
        var postWidth = RunWidth(a, (int)left.X - 16, (int)left.X + 16, (int)left.Y, horizontal: true, ref1: (5, (int)left.Y));
        var expectedPost = WorldLinesScene.PostWidth * WorldLinesScene.PixelsPerMeter(WorldLinesScene.PostDistance, h);

        // The line across the floor: its coverage-weighted height down a column off the centre line.
        var cross = WorldLinesScene.ToPixel(new Vector3(0, 0, -WorldLinesScene.CrossDistance), w, h);
        var column = w / 2 + w / 8;
        var crossRow = (int)cross.Y;
        var crossWidth = RunWidth(a, crossRow - 10, crossRow + 10, column, horizontal: false, ref1: (column, crossRow - 14));
        var expectedCross = WorldLinesScene.CrossWidth * WorldLinesScene.PixelsPerMeter(WorldLinesScene.CrossDistance, h);

        // The line along the floor: every row from just below the horizon down shows it against the floor beside it.
        var weakest = float.MaxValue;
        var weakestRow = -1;
        for (var y = h / 2 + 4; y < h; y++)
        {
            if (Math.Abs(y - crossRow) <= 6)
                continue;
            var best = RowPeak(a, w, y);
            if (best < weakest)
                (weakest, weakestRow) = (best, y);
        }

        // Far away the line is under a pixel wide: one pixel, fainter than where it is whole (not as bright and dashed).
        var farRow = h / 2 + h / 60;
        var farWidth = WorldLinesScene.GroundWidth * WorldLinesScene.PixelsPerMeter(WorldLinesScene.EyeHeight / (farRow + 0.5f - h * 0.5f) * WorldLinesScene.PixelsPerMeter(1f, h), h);
        var far = RowPeak(a, w, farRow);
        var near = RowPeak(a, w, h - 2);

        var ignoreOne = PeakRed(a, left, w);
        var ignoreHigh = PeakRed(b, left, w);
        var right = WorldLinesScene.ToPixel(new Vector3(WorldLinesScene.PostX, middle, -WorldLinesScene.PostDistance), w, h);
        var exposedOne = PeakRed(a, right, w);
        var exposedHigh = PeakRed(b, right, w);
        TestContext.Current.SendDiagnosticMessage(
            $"post {postWidth:0.00} px (expected {expectedPost:0.00}); cross {crossWidth:0.00} px (expected {expectedCross:0.00}); " +
            $"weakest floor row {weakestRow}: {weakest:0}; far row {farRow} ({farWidth:0.00} px wide) {far:0} vs near {near:0}; red ignore {ignoreHigh} (exp 1: {ignoreOne}), exposed {exposedHigh} (exp 1: {exposedOne})");

        Assert.InRange(postWidth, expectedPost - 1.2f, expectedPost + 1.2f);
        Assert.InRange(crossWidth, expectedCross - 1.2f, expectedCross + 1.2f);
        Assert.True(weakest >= 12, $"the line along the floor breaks up at row {weakestRow} (difference {weakest})");
        Assert.True(farWidth < 0.4f && far < near * 0.6f, $"the far line ({farWidth:0.00} px) is not faded: {far} vs {near}");
        Assert.InRange(ignoreHigh, ignoreOne - 3, ignoreOne + 3);
        Assert.InRange(exposedOne, ignoreOne - 3, ignoreOne + 3); // at exposure 1 the flag changes nothing
        Assert.True(exposedHigh > exposedOne + 25, $"the exposed post did not brighten: {exposedHigh} vs {exposedOne}");
    }

    [Fact]
    public void ReAddingWorldLinesEveryFrameAllocatesNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
            "world-lines", Output("world-lines-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Steady-state frames allocated {result.AllocatedBytes} managed bytes.");
        Gates.AssertValidationClean(result);
    }

    // The coverage-weighted width (Σ difference / peak) of the run of pixels from `from` to `to` along a row (horizontal)
    // or a column that differ from the reference pixel.
    private static float RunWidth(PngImage image, int from, int to, int at, bool horizontal, (int X, int Y) ref1)
    {
        var background = Pixel(image, ref1.X, ref1.Y);
        var sum = 0f;
        var peak = 0f;
        for (var i = from; i <= to; i++)
        {
            var d = Difference(horizontal ? Pixel(image, i, at) : Pixel(image, at, i), background);
            if (d < 12)
                continue;
            sum += d;
            peak = MathF.Max(peak, d);
        }

        return peak > 0 ? sum / peak : 0f;
    }

    // The strongest difference of the centre column's pixels from the floor beside them on row y.
    private static float RowPeak(PngImage image, int width, int y)
    {
        var floor = Pixel(image, width / 2 + width / 10, y);
        var best = 0f;
        for (var x = width / 2 - 3; x <= width / 2 + 2; x++)
            best = MathF.Max(best, Difference(Pixel(image, x, y), floor));
        return best;
    }

    private static int PeakRed(PngImage image, Vector2 center, int width)
    {
        var peak = 0;
        var y = (int)center.Y;
        for (var x = Math.Max((int)center.X - 8, 0); x <= Math.Min((int)center.X + 8, width - 1); x++)
            peak = Math.Max(peak, image.Pixels[(y * image.Width + x) * 4]);
        return peak;
    }

    private static (int R, int G, int B) Pixel(PngImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    private static float Difference((int R, int G, int B) a, (int R, int G, int B) b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
}
