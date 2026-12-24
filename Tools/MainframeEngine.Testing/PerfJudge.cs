using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MainframeEngine.Testing;

/// <summary>What <c>mfe perf</c> prints with <c>--json</c> and writes as <c>perf.json</c> (docs/tools/perf-runs.md#the-verdict).</summary>
public sealed class PerfResults
{
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;

    /// <summary>No scenario is slower than its baseline and none failed.</summary>
    public bool Passed { get; set; }

    public string? Commit { get; set; }
    public string Configuration { get; set; } = "";
    public int Runs { get; set; }
    public double TolerancePercent { get; set; }
    public List<PerfResult> Scenarios { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, ScenarioJsonContext.Default.PerfResults);
}

/// <summary>One scenario's runs against its baseline.</summary>
public sealed class PerfResult
{
    public string Name { get; set; } = "";
    public string Device { get; set; } = "";

    /// <summary><c>slower</c>, <c>faster</c>, <c>same</c>, <c>noBaseline</c> or <c>failed</c>.</summary>
    public string Verdict { get; set; } = "";

    /// <summary>Why there is no comparison, or what failed.</summary>
    public string? Detail { get; set; }

    public int Frames { get; set; }

    /// <summary>The commit that the baseline was recorded from.</summary>
    public string? BaselineCommit { get; set; }

    public List<PerfMetric> Metrics { get; set; } = [];
}

public sealed class PerfMetric
{
    /// <summary><c>cpu p50</c>, <c>cpu p95</c>, <c>gpu p50</c> or <c>gpu p95</c>.</summary>
    public string Name { get; set; } = "";

    /// <summary>The median of <see cref="Runs"/>, in milliseconds.</summary>
    public double Ms { get; set; }

    public double? BaselineMs { get; set; }

    /// <summary>Against the baseline; positive is slower.</summary>
    public double? ChangePercent { get; set; }

    /// <summary><c>slower</c>, <c>faster</c>, <c>same</c>, or null without a baseline.</summary>
    public string? Verdict { get; set; }

    public List<double> Runs { get; set; } = [];
}

/// <summary>Compares runs of a scenario with what it took before.</summary>
public static class PerfJudge
{
    public const double DefaultTolerancePercent = 10;

    /// <summary>A difference below this many milliseconds is the clock's, whatever share of a short frame it is.</summary>
    public const double NoiseMs = 0.05;

    /// <summary>The name a baseline has for the machine: the GPU, or the processor where nothing was drawn.</summary>
    public static string DeviceOf(RunReportFile report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Device?.Name ?? string.Create(CultureInfo.InvariantCulture,
            $"headless ({(OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsWindows() ? "Windows" : "Linux")} {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} cores)");
    }

    public static PerfResult Judge(Scenario scenario, IReadOnlyList<RunReportFile> runs, PerfBaseline baseline, string configuration, double tolerancePercent)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(baseline);
        var result = new PerfResult { Name = scenario.Name, Frames = scenario.Frames, Device = DeviceOf(runs[0]) };
        if (runs.FirstOrDefault(static r => r.Exit.Code != 0 || r.Timings is null) is { } bad)
        {
            result.Verdict = "failed";
            result.Detail = bad.Exit.Code == 0 ? "The run timed no frame." : $"The run ended with {bad.Exit.Reason} (exit code {bad.Exit.Code}): {bad.Exit.Detail}";
            return result;
        }

        Add("cpu p50", static t => t.Cpu.P50);
        Add("cpu p95", static t => t.Cpu.P95);
        Add("gpu p50", static t => t.Gpu?.P50);
        Add("gpu p95", static t => t.Gpu?.P95);

        var record = baseline.Devices.GetValueOrDefault(result.Device)?.Scenarios.GetValueOrDefault(scenario.Name);
        result.Detail = record switch
        {
            null => $"No baseline of {result.Device}: record one with --update.",
            _ when record.Frames != scenario.Frames => $"The baseline is of {record.Frames} frames: record it again with --update.",
            _ when record.Configuration != configuration => $"The baseline is of a {record.Configuration} build.",
            _ => null,
        };
        if (record is null || result.Detail is not null)
        {
            result.Verdict = "noBaseline";
            return result;
        }

        result.BaselineCommit = record.Commit;
        foreach (var metric in result.Metrics)
        {
            if (!record.Milliseconds.TryGetValue(metric.Name, out var before))
                continue;
            var difference = metric.Ms - before;
            metric.BaselineMs = before;
            metric.ChangePercent = before > 0 ? Math.Round(100 * difference / before, 1) : null;
            metric.Verdict = Math.Abs(difference) <= Math.Max(NoiseMs, before * tolerancePercent / 100) ? "same" : difference > 0 ? "slower" : "faster";
        }

        result.Verdict = result.Metrics.Exists(static m => m.Verdict == "slower") ? "slower"
            : result.Metrics.Exists(static m => m.Verdict == "faster") ? "faster"
            : "same";
        return result;

        void Add(string name, Func<RunTimings, double?> read)
        {
            var values = runs.Select(r => read(r.Timings!)).OfType<double>().Select(static v => Math.Round(v, 3)).ToList();
            if (values.Count == runs.Count) // a GPU without timestamps has none
                result.Metrics.Add(new PerfMetric { Name = name, Ms = Median(values), Runs = values });
        }
    }

    /// <summary>Makes a result what later runs on its device are compared with.</summary>
    public static void Record(PerfBaseline baseline, PerfResult result, string configuration, string? commit)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(result);
        if (!baseline.Devices.TryGetValue(result.Device, out var device))
            baseline.Devices[result.Device] = device = new PerfDevice();
        device.Scenarios[result.Name] = new PerfRecord
        {
            Commit = commit,
            Configuration = configuration,
            Frames = result.Frames,
            Milliseconds = new SortedDictionary<string, double>(result.Metrics.ToDictionary(static m => m.Name, static m => m.Ms), StringComparer.Ordinal),
        };
    }

    // A run that something else on the machine disturbed does not move it.
    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : Math.Round((sorted[middle - 1] + sorted[middle]) / 2, 3);
    }
}
