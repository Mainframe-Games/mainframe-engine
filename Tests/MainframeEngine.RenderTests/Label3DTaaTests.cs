using System.Globalization;
using System.Numerics;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// In-world text under TAA: batched <see cref="Label3D"/>s write their own depth and motion vectors before the resolve,
/// so a label that moves against its background (a name tag above a walking character, or a still tag while the camera
/// follows it) stays as sharp as a still one and leaves no trail. Each label is compared with a 4× supersampled run of
/// the same frame without anti-aliasing.
/// </summary>
public class Label3DTaaTests
{
    // 640x480 framebuffer pixels on every platform: --size is in points, which the canonical scale multiplies (2 on
    // macOS, 1 elsewhere), and the glyph pixel counts below are for that size.
    private static readonly string Size = FormattableString.Invariant(
        $"{(int)(640 / HostOptions.CanonicalScale)}x{(int)(480 / HostOptions.CanonicalScale)}");
    private const int Supersample = 4;
    private const uint Frame = 60;
    private static readonly string[] RowNames = ["blended", "cutout", "no depth test", "cutout mesh"];

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static string Invariant(float value) => value.ToString(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMovingLabelStaysSharpAndLeavesNoTrail(bool cameraFollows)
    {
        var name = cameraFollows ? "taa-label-follow" : "taa-label";
        var at = Frame.ToString(CultureInfo.InvariantCulture);
        var count = cameraFollows ? "1" : "0";
        var taa = HostRunner.Run("taa-label", Output(name), "--size", Size, "--capture", at, "--aa", "taa", "--count", count, "--hidden");
        var reference = HostRunner.Run("taa-label", Output(name + "-reference"), "--size", Size, "--capture", at, "--aa", "none", "--count", count,
            "--scale", Invariant(HostOptions.CanonicalScale * Supersample), "--hidden");
        Gates.AssertValidationClean(taa);
        Gates.AssertValidationClean(reference);

        var resolved = Png.ReadRgba8(taa.Captures.Single(c => c.Frame == Frame).Path);
        var truth = TaaTests.LinearDownsample(Png.ReadRgba8(reference.Captures.Single(c => c.Frame == Frame).Path), Supersample);
        var x = TaaLabelScene.LabelX(Frame);
        var cameraX = cameraFollows ? x : 0f;
        var half = TaaLabelScene.LabelHalfSize;
        var failures = new List<string>();
        var metrics = new List<string>();
        var labelErrors = new double[TaaLabelScene.Rows.Length];
        for (var row = 0; row < TaaLabelScene.Rows.Length; row++)
        {
            var y = TaaLabelScene.Rows[row];
            var min = TaaLabelScene.ToPixel(new Vector2(x - half.X, y + half.Y), cameraX, resolved.Width, resolved.Height);
            var max = TaaLabelScene.ToPixel(new Vector2(x + half.X, y - half.Y), cameraX, resolved.Width, resolved.Height);
            // The text: how much of the reference's glyph interiors (white; the stripes are grey) TAA kept white.
            var (kept, interior) = TextKept(resolved, truth, min, max);
            // The whole label (glyph edges and outline included) against the reference.
            labelErrors[row] = RegionError(resolved, truth, min, max);
            // The trail: the band the label crossed (still camera), or the band beside it (following camera), against
            // the same band of the reference, where only the wall shows.
            var width = max.X - min.X;
            var trail = RegionError(resolved, truth, new Vector2(min.X - width, min.Y), new Vector2(min.X - 0.05f * width, max.Y));
            // What the wall alone differs by: the same columns between this label's row and the next.
            var gap = (max.Y - min.Y) * 0.5f;
            var wall = RegionError(resolved, truth, new Vector2(min.X - width, max.Y + gap), new Vector2(min.X - 0.05f * width, max.Y + 2f * gap));
            var line = $"{name} {RowNames[row]}: text kept {kept:P0} of {interior} interior pixels, label error {labelErrors[row]:F2}, trail error {trail:F2}, wall error {wall:F2}";
            TestContext.Current.SendDiagnosticMessage(line);
            metrics.Add(line);
            if (interior < 200)
                failures.Add($"{RowNames[row]}: only {interior} glyph interior pixels in the reference (the label is not where the test looks).");
            // Without the labels' own motion vectors: 1 % (still camera) and 15 % (following) for blended text, 37-40 % for cutouts.
            if (kept < 0.85)
                failures.Add($"{RowNames[row]}: TAA kept {kept:P0} of the text's interior white (smeared).");
            // A guard for the depth the labels now write (a trail was 0.4 over the wall's error before, 0.2 after).
            if (trail > wall + 0.5)
                failures.Add($"{RowNames[row]}: the band behind the label is {trail:F2} from the reference, the wall alone {wall:F2} (a trail).");
        }

        // The shadow-casting cutout is a mesh the depth prepass draws: what a surface with its own motion vectors looks
        // like. The batched cutout (no outline either) must match it (1.7-2.3× before, 0.97× after); the outlined blended
        // labels have about twice the edge (3.5-4.6× before, 1.9-2.0× after).
        var mesh = labelErrors[3];
        if (labelErrors[1] > 1.25 * mesh)
            failures.Add($"cutout: {labelErrors[1]:F2} from the reference, the prepassed cutout mesh {mesh:F2}.");
        foreach (var row in new[] { 0, 2 })
            if (labelErrors[row] > 2.6 * mesh)
                failures.Add($"{RowNames[row]}: {labelErrors[row]:F2} from the reference, the prepassed cutout mesh {mesh:F2}.");

        File.WriteAllLines(Path.Combine(Output(name), "metrics.txt"), metrics); // the numbers, beside the frame
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void MovingLabelsUnderTaaAllocateNothing()
    {
        const int warmup = 60, measured = 120;
        var result = HostRunner.Run("taa-label", Output("taa-label-alloc"), "--size", Size, "--aa", "taa", "--count", "1",
            "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertValidationClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Labels under TAA allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    // Of the pixels the reference shows white (min channel above 215: inside a glyph), the share TAA shows nearly as white.
    private static (double Kept, int Interior) TextKept(PngImage image, PngImage reference, Vector2 min, Vector2 max)
    {
        int interior = 0, kept = 0;
        for (var y = Math.Max(0, (int)min.Y); y < Math.Min(image.Height, (int)max.Y); y++)
        {
            for (var x = Math.Max(0, (int)min.X); x < Math.Min(image.Width, (int)max.X); x++)
            {
                var i = (y * image.Width + x) * 4;
                if (Math.Min(reference.Pixels[i], Math.Min(reference.Pixels[i + 1], reference.Pixels[i + 2])) < 215)
                    continue;
                interior++;
                if (Math.Min(image.Pixels[i], Math.Min(image.Pixels[i + 1], image.Pixels[i + 2])) >= 190)
                    kept++;
            }
        }

        return (interior == 0 ? 0 : (double)kept / interior, interior);
    }

    // Mean absolute difference per colour channel (0–255) inside the rectangle.
    private static double RegionError(PngImage a, PngImage b, Vector2 min, Vector2 max)
    {
        long sum = 0, n = 0;
        for (var y = Math.Max(0, (int)min.Y); y < Math.Min(a.Height, (int)max.Y); y++)
        {
            for (var x = Math.Max(0, (int)min.X); x < Math.Min(a.Width, (int)max.X); x++)
            {
                var i = (y * a.Width + x) * 4;
                for (var c = 0; c < 3; c++)
                    sum += Math.Abs(a.Pixels[i + c] - b.Pixels[i + c]);
                n += 3;
            }
        }

        return n == 0 ? 0 : (double)sum / n;
    }
}
