using System.Globalization;
using System.Text.Json;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>
/// The tolerances of the baseline comparison (docs/upgrade/2.0/sameness.md). Parallel code may sum floats in another
/// order, so floats are not compared exactly. Every loosening is a reviewed change to this file.
/// </summary>
internal static class BaselineTolerances
{
    /// <summary>Positions: 0.1 mm (2D: a ten-thousandth of a pixel).</summary>
    public const double Position = 1e-4;

    /// <summary>Rotations: 0.01° as a quaternion component or in radians.</summary>
    public const double Rotation = 1e-4;

    /// <summary>Other floats: relative, and absolute below 1.</summary>
    public const double Relative = 1e-5;

    /// <summary>
    /// Events may come this many ticks later: a signal handler of 1.x ran within the fixed step, and a system reads the event after it, when the tick has gone on.
    /// </summary>
    public const long EventTicks = 1;

    /// <summary>Pictures, as the render goldens: a channel may differ by this much.</summary>
    public const int PictureChannel = 4;

    /// <summary>Pictures, as the render goldens: at most this share of the pixels may differ by more.</summary>
    public const double PictureDifferingPercent = 0.5;

    public static double Of(string value) => value switch
    {
        "position" => Position,
        "rotation" => Rotation,
        _ => Relative,
    };
}

/// <summary>What a comparison of two baseline folders found; <see cref="Failure"/> is null when they match.</summary>
internal sealed record BaselineComparison(int Ticks, int Events, int Pictures, string? PicturesSkipped, string? Failure);

/// <summary>
/// Compares a run's <c>watch.jsonl</c> and screenshots with a recorded baseline (issue #430): values per tick within
/// <see cref="BaselineTolerances"/>, events in order, pictures only when both were made on the same device.
/// </summary>
internal static class Baseline
{
    public const string WatchFile = "watch.jsonl";

    public static BaselineComparison Compare(string expectedDirectory, string actualDirectory)
    {
        var expected = Read(Path.Combine(expectedDirectory, WatchFile));
        var actual = Read(Path.Combine(actualDirectory, WatchFile));
        if (Values(expected, actual) is { } valueFailure)
            return new BaselineComparison(0, 0, 0, null, valueFailure);
        if (Events(expected, actual) is { } eventFailure)
            return new BaselineComparison(expected.Ticks.Count, 0, 0, null, eventFailure);

        var pictures = Directory.GetFiles(expectedDirectory, "frame-*.png").Order(StringComparer.Ordinal).ToArray();
        if (expected.Device != actual.Device)
        {
            var skipped = pictures.Length == 0 ? null : $"pictures not compared: recorded on '{expected.Device}', this is '{actual.Device}'";
            return new BaselineComparison(expected.Ticks.Count, expected.Events.Count, 0, skipped, null);
        }

        foreach (var picture in pictures)
        {
            if (Picture(picture, Path.Combine(actualDirectory, Path.GetFileName(picture))) is { } pictureFailure)
                return new BaselineComparison(expected.Ticks.Count, expected.Events.Count, 0, null, pictureFailure);
        }

        return new BaselineComparison(expected.Ticks.Count, expected.Events.Count, pictures.Length, null, null);
    }

    private sealed record Run(string Device, List<(long Tick, JsonElement Values)> Ticks, List<(long Tick, string Kind, string Name)> Events);

    private static Run Read(string path)
    {
        if (!File.Exists(path))
            throw new InputException($"{path} is missing.");
        var ticks = new List<(long, JsonElement)>();
        var events = new List<(long, string, string)>();
        var device = "";
        var number = 0;
        foreach (var line in File.ReadLines(path))
        {
            number++;
            if (line.Length == 0)
                continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (number == 1)
                    device = root.TryGetProperty("device", out var d) ? d.GetString() ?? "" : "";
                else if (root.TryGetProperty("event", out var kind))
                    events.Add((root.GetProperty("tick").GetInt64(), kind.GetString() ?? "", root.GetProperty("name").GetString() ?? ""));
                else
                    ticks.Add((root.GetProperty("tick").GetInt64(), root.GetProperty("values").Clone()));
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new InputException($"{path} line {number}: {e.Message}");
            }
        }

        return new Run(device, ticks, events);
    }

    private static string? Values(Run expected, Run actual)
    {
        for (var i = 0; i < expected.Ticks.Count; i++)
        {
            var (tick, values) = expected.Ticks[i];
            if (i >= actual.Ticks.Count)
                return $"FAIL tick {tick}\n     the run ended here; {Count(i)} ticks matched";
            if (actual.Ticks[i].Tick != tick)
                return $"FAIL tick {tick}\n     the run is at tick {actual.Ticks[i].Tick} on this update (another --fixed-fps or physics rate?); {Count(i)} ticks matched";
            foreach (var node in values.EnumerateObject())
            {
                if (!actual.Ticks[i].Values.TryGetProperty(node.Name, out var other))
                    return First(tick, node.Name, "is not watched in this run", i);
                if (node.Value.ValueKind != JsonValueKind.Object || other.ValueKind != JsonValueKind.Object)
                {
                    if (node.Value.ValueKind != other.ValueKind)
                        return First(tick, node.Name, node.Value.ValueKind == JsonValueKind.Null ? "was not in the scene, and now is" : "was in the scene, and now is not", i);
                    continue;
                }

                foreach (var value in node.Value.EnumerateObject())
                {
                    if (!other.TryGetProperty(value.Name, out var now))
                        return First(tick, node.Name, $"{value.Name} is not written in this run", i);
                    if (Differs(value.Name, value.Name, value.Value, now) is { } difference)
                        return First(tick, node.Name, difference, i);
                }
            }
        }

        return actual.Ticks.Count > expected.Ticks.Count
            ? $"FAIL tick {actual.Ticks[expected.Ticks.Count].Tick}\n     the baseline ends here and this run goes on; {Count(expected.Ticks.Count)} ticks matched"
            : null;

        static string First(long tick, string node, string difference, int matched) =>
            $"FAIL tick {tick}  {node}\n     {difference}\n     first divergent value; {Count(matched)} ticks matched";

        static string Count(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
    }

    // The first difference between two values, as "name  1.25 -> 1.2731  (tolerance 0.0001)", or null.
    private static string? Differs(string value, string label, JsonElement expected, JsonElement actual)
    {
        if (expected.ValueKind == JsonValueKind.Array && actual.ValueKind == JsonValueKind.Array && expected.GetArrayLength() == actual.GetArrayLength())
        {
            var index = 0;
            foreach (var element in expected.EnumerateArray())
            {
                var axis = index < 4 ? "xyzw"[index..(index + 1)] : index.ToString(CultureInfo.InvariantCulture);
                if (Differs(value, $"{label}.{axis}", element, actual[index]) is { } difference)
                    return difference;
                index++;
            }

            return null;
        }

        if (expected.ValueKind == JsonValueKind.Number && actual.ValueKind == JsonValueKind.Number)
        {
            if (expected.TryGetInt64(out var a) && actual.TryGetInt64(out var b))
                return a == b ? null : $"{label}  {a} -> {b}  (integers are exact)";
            double x = expected.GetDouble(), y = actual.GetDouble();
            var tolerance = BaselineTolerances.Of(value);
            if (tolerance == BaselineTolerances.Relative)
                tolerance *= Math.Max(1.0, Math.Abs(x));
            return Math.Abs(x - y) <= tolerance
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{label}  {x:0.######} -> {y:0.######}  (tolerance {tolerance:0.######})");
        }

        return expected.GetRawText() == actual.GetRawText() ? null : $"{label}  {expected.GetRawText()} -> {actual.GetRawText()}";
    }

    private static string? Events(Run expected, Run actual)
    {
        for (var i = 0; i < Math.Max(expected.Events.Count, actual.Events.Count); i++)
        {
            if (i < expected.Events.Count && i < actual.Events.Count && Same(expected.Events[i], actual.Events[i]))
                continue;
            var was = i < expected.Events.Count ? Describe(expected.Events[i]) : "no event";
            var now = i < actual.Events.Count ? Describe(actual.Events[i]) : "no event";
            return $"FAIL event {i + 1}\n     {was} -> {now}\n     first divergent event; {i} events matched";
        }

        return null;

        // A save is written by a worker thread: the update it finishes on is not part of the comparison.
        static bool Same((long Tick, string Kind, string Name) was, (long Tick, string Kind, string Name) now) =>
            was.Kind == now.Kind && was.Name == now.Name && (was.Kind == "save" || now.Tick - was.Tick is >= 0 and <= BaselineTolerances.EventTicks);

        static string Describe((long Tick, string Kind, string Name) e) =>
            e.Kind == "save" ? $"save '{e.Name}'" : $"{e.Kind} '{e.Name}' at tick {e.Tick}";
    }

    private static string? Picture(string expectedPath, string actualPath)
    {
        var name = Path.GetFileName(expectedPath);
        if (!File.Exists(actualPath))
            return $"FAIL {name}\n     this run saved no such picture";
        var expected = MainframeEngine.Png.ReadRgba8(expectedPath);
        var actual = MainframeEngine.Png.ReadRgba8(actualPath);
        if (expected.Width != actual.Width || expected.Height != actual.Height)
            return $"FAIL {name}\n     {expected.Width}x{expected.Height} -> {actual.Width}x{actual.Height}";
        var differing = 0;
        for (var i = 0; i < expected.Pixels.Length; i += 4)
        {
            for (var c = 0; c < 4; c++)
            {
                if (Math.Abs(expected.Pixels[i + c] - actual.Pixels[i + c]) > BaselineTolerances.PictureChannel)
                {
                    differing++;
                    break;
                }
            }
        }

        var percent = 100.0 * differing / Math.Max(1, expected.Width * expected.Height);
        return percent <= BaselineTolerances.PictureDifferingPercent
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"FAIL {name}\n     {percent:0.##}% of the pixels differ (limit {BaselineTolerances.PictureDifferingPercent}%)");
    }
}
