using System.Text.Json;

namespace MainframeEngine.Testing;

/// <summary>
/// The frame times that <c>mfe perf</c> compares with: <see cref="FileName"/> beside the scenarios, with a part for each device, because times of two
/// machines say nothing about each other (docs/tools/perf-runs.md#the-baseline).
/// </summary>
public sealed class PerfBaseline
{
    public const int CurrentFormat = 1;
    public const string FileName = "perf-baseline.json";

    public int Format { get; set; } = CurrentFormat;

    /// <summary>By the device's name, as the run report has it, or <see cref="PerfJudge.DeviceOf"/> says it without a renderer.</summary>
    public SortedDictionary<string, PerfDevice> Devices { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Reads the file; an empty baseline when there is none.</summary>
    public static PerfBaseline Load(string path)
    {
        if (!File.Exists(path))
            return new PerfBaseline();
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), ScenarioJsonContext.Default.PerfBaseline) is { Format: CurrentFormat } baseline
                ? baseline
                : throw new InvalidDataException($"{path} is not a baseline of format {CurrentFormat}.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, ScenarioJsonContext.Default.PerfBaseline) + "\n");
}

public sealed class PerfDevice
{
    /// <summary>By name.</summary>
    public SortedDictionary<string, PerfRecord> Scenarios { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>What a scenario took when it was recorded.</summary>
public sealed class PerfRecord
{
    /// <summary>The engine's commit.</summary>
    public string? Commit { get; set; }

    public string Configuration { get; set; } = "";

    /// <summary>The frames of each run: another number is another measurement.</summary>
    public int Frames { get; set; }

    /// <summary>Milliseconds by metric (<c>cpu p50</c>): the median of the runs.</summary>
    public SortedDictionary<string, double> Milliseconds { get; set; } = new(StringComparer.Ordinal);
}
