using System.Globalization;

namespace MainframeEngine.Testing;

/// <summary>What <see cref="GoldenImage.Compare"/> found; <see cref="Failure"/> is null when the picture is the golden's.</summary>
public sealed record GoldenComparison(double DifferingPercent, int MaxChannelDelta, string? DiffPath, string? Failure);

/// <summary>A picture against the one that was looked at and committed (docs/tools/scenario-tests.md#goldens).</summary>
public static class GoldenImage
{
    /// <summary>
    /// Compares two PNG files. When they differ, <c>x.expected.png</c> (the golden) and <c>x.diff.png</c> (what differs, in red) are
    /// written beside <paramref name="actualPath"/>.
    /// </summary>
    public static GoldenComparison Compare(string goldenPath, string actualPath,
        int channelTolerance = ImageComparison.DefaultChannelTolerance,
        double maxDifferingPercent = ImageComparison.DefaultMaxDifferingPercent)
    {
        ArgumentException.ThrowIfNullOrEmpty(goldenPath);
        ArgumentException.ThrowIfNullOrEmpty(actualPath);
        var expected = Png.ReadRgba8(goldenPath);
        var actual = Png.ReadRgba8(actualPath);
        var result = ImageComparison.Compare(expected, actual, channelTolerance);
        if (ImageComparison.IsMatch(result, maxDifferingPercent))
            return new GoldenComparison(result.DifferingPercent, result.MaxChannelDelta, null, null);

        var stem = Path.Combine(Path.GetDirectoryName(actualPath)!, Path.GetFileNameWithoutExtension(actualPath));
        File.Copy(goldenPath, stem + ".expected.png", overwrite: true);
        if (result.DiffImage is null)
            return new GoldenComparison(result.DifferingPercent, result.MaxChannelDelta, null,
                $"is {actual.Width}x{actual.Height}, the golden is {expected.Width}x{expected.Height}");

        var diff = stem + ".diff.png";
        Png.WriteRgba8(diff, actual.Width, actual.Height, result.DiffImage);
        return new GoldenComparison(result.DifferingPercent, result.MaxChannelDelta, diff, string.Create(CultureInfo.InvariantCulture,
            $"{result.DifferingPixels} pixels ({result.DifferingPercent:0.###}% > {maxDifferingPercent}%) differ from the golden by more than ±{channelTolerance}, at most by {result.MaxChannelDelta}. See {diff}"));
    }
}
