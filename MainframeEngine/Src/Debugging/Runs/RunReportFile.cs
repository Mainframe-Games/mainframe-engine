using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainframeEngine;

/// <summary>
/// The JSON a run writes with <c>--report</c> (docs/tools/run-reports.md#the-report). Tools read it with <see cref="Load"/>.
/// Members are only ever added within a <see cref="Format"/>.
/// </summary>
public sealed class RunReportFile
{
    /// <summary>The format this engine writes.</summary>
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public string Engine { get; set; } = "";
    public string? Commit { get; set; }

    /// <summary>The project's name; null when it did not load.</summary>
    public string? Project { get; set; }

    /// <summary>The scene on screen when the run ended.</summary>
    public string? Scene { get; set; }

    public IReadOnlyList<string> Arguments { get; set; } = [];
    public DateTime Started { get; set; }
    public double Seconds { get; set; }
    public RunExit Exit { get; set; } = new();

    /// <summary>Updates with the game on screen, counted as <c>--screenshot-at</c> counts them.</summary>
    public long Frames { get; set; }

    /// <summary>Fixed steps since the start scene entered.</summary>
    public long Ticks { get; set; }

    public int Seed { get; set; }

    /// <summary>What drew the frames; null without a renderer.</summary>
    public RunDevice? Device { get; set; }

    /// <summary>The <c>--replay-input</c> file against this run; null without one.</summary>
    public RunReplay? Replay { get; set; }

    /// <summary>Null when no frame was recorded (the run did not start, or it hung).</summary>
    public RunTimings? Timings { get; set; }

    /// <summary>The <c>--budget</c> limits.</summary>
    public List<RunBudget> Budgets { get; set; } = [];

    public RunLog Log { get; set; } = new();

    /// <summary>Null without a renderer.</summary>
    public RunValidation? Validation { get; set; }

    public RunAllocations Allocations { get; set; } = new();
    public List<RunScreenshot> Screenshots { get; set; } = [];

    /// <summary>Files that hot reload applied while the game ran: from the first one on, the run is not one of the files it started with.</summary>
    public List<RunReload> Reloads { get; set; } = [];

    /// <summary>What the game passed to <see cref="RunReport.Check"/>, in the order of their first call.</summary>
    public List<RunCheck> Checks { get; set; } = [];

    /// <summary>What the game passed to <see cref="RunReport.Value"/>.</summary>
    public Dictionary<string, double> Values { get; set; } = [];

    /// <summary>The profiler's counters over the run (<c>Draw calls</c>, <c>GPU memory used</c>, the game's own), and the world's size.</summary>
    public Dictionary<string, RunCounter> Counters { get; set; } = [];

    /// <summary>The folder of the crash report, after a crash.</summary>
    public string? CrashReport { get; set; }

    /// <summary>The <c>--log-json</c> file.</summary>
    public string? LogFile { get; set; }

    /// <summary>
    /// Reads a report. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read, and
    /// <see cref="InvalidDataException"/> when it is not a report of this format.
    /// </summary>
    public static RunReportFile Load(string path)
    {
        try
        {
            var report = JsonSerializer.Deserialize(File.ReadAllBytes(path), RunReportJsonContext.Default.RunReportFile); // disk-io: a tool reads the report of a run
            return report is { Format: CurrentFormat }
                ? report
                : throw new InvalidDataException($"{path} is not a run report of format {CurrentFormat}.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is not a run report: {e.Message}", e);
        }
    }

    internal string ToJson() => JsonSerializer.Serialize(this, RunReportJsonContext.Default.RunReportFile);

    // Written beside and moved over: a reader never sees half a report.
    internal void Save(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>How a run ended.</summary>
public sealed class RunExit
{
    public int Code { get; set; }

    /// <summary>
    /// <c>maxFrames</c>, <c>quit</c> (the game or the window), <c>startFailed</c>, <c>failOn</c>, <c>check</c>, <c>timeout</c> or <c>crash</c>.
    /// </summary>
    public string Reason { get; set; } = "";

    /// <summary>For <c>failOn</c>, the condition: <c>error</c>, <c>warning</c>, <c>validation</c>, <c>alloc</c>, <c>budget</c> or <c>divergence</c>.</summary>
    public string? Condition { get; set; }

    /// <summary>One sentence for people: the log line, the check, the exception.</summary>
    public string? Detail { get; set; }

    /// <summary>The frame it happened in (0: before the start scene was on screen).</summary>
    public long Frame { get; set; }

    /// <summary>The source file and line of the log call, for <c>error</c> and <c>warning</c>.</summary>
    public string? File { get; set; }

    public int? Line { get; set; }
}

/// <summary>The GPU of a run.</summary>
public sealed class RunDevice
{
    public string Name { get; set; } = "";

    /// <summary><c>IntegratedGpu</c>, <c>DiscreteGpu</c>, <c>VirtualGpu</c>, <c>Cpu</c> or <c>Other</c>.</summary>
    public string Type { get; set; } = "";

    /// <summary>The driver's short name, as golden folders have it (<see cref="GpuInfo.DriverTag"/>).</summary>
    public string Driver { get; set; } = "";
}

/// <summary>How a replay compares with the state hashes in its file.</summary>
public sealed class RunReplay
{
    public string File { get; set; } = "";

    /// <summary>Hashes compared: up to the first difference.</summary>
    public int Hashes { get; set; }

    /// <summary>The first fixed tick before which the state is not the recorded one; null while all are.</summary>
    public long? DivergedAt { get; set; }

    public string? Expected { get; set; }
    public string? Actual { get; set; }
}

/// <summary>Percentiles in milliseconds.</summary>
public class RunPercentiles
{
    public double P50 { get; set; }
    public double P95 { get; set; }
    public double P99 { get; set; }
    public double Max { get; set; }
}

/// <summary>Frame times over the frames the profiler still held at the end.</summary>
public sealed class RunTimings
{
    /// <summary>Frames summarised (the last ones of a run longer than the profiler's history).</summary>
    public int Frames { get; set; }

    /// <summary>Update and render on the main thread, without waiting for the GPU or the display.</summary>
    public RunPercentiles Cpu { get; set; } = new();

    /// <summary>Null when the GPU was not timed.</summary>
    public RunPercentiles? Gpu { get; set; }

    /// <summary>The main thread's outer scopes, slowest p95 first: their time per frame, over the frames they ran in.</summary>
    public List<RunMarker> Markers { get; set; } = [];

    public List<RunMarker> GpuPasses { get; set; } = [];

    /// <summary>The five frames with the most CPU time.</summary>
    public List<RunSpike> Slowest { get; set; } = [];
}

public sealed class RunMarker : RunPercentiles
{
    public string Name { get; set; } = "";
    public int Frames { get; set; }
}

public sealed class RunSpike
{
    public long Frame { get; set; }
    public double CpuMs { get; set; }
    public double? GpuMs { get; set; }

    /// <summary>The main-thread scope that took the most time itself, without the scopes inside it.</summary>
    public string? Scope { get; set; }

    public double? ScopeMs { get; set; }
}

/// <summary>One limit of <c>--budget</c> against the run's p95.</summary>
public sealed class RunBudget
{
    /// <summary><c>cpu</c> or <c>gpu</c>.</summary>
    public string Name { get; set; } = "";

    public double LimitMs { get; set; }

    /// <summary>Null when nothing was measured, which is a breach.</summary>
    public double? P95 { get; set; }

    public bool Passed { get; set; }
}

public sealed class RunLog
{
    /// <summary>Error and fatal entries.</summary>
    public int ErrorCount { get; set; }

    public int WarningCount { get; set; }

    /// <summary>The first 20.</summary>
    public List<RunLogEntry> Errors { get; set; } = [];

    /// <summary>The first 20.</summary>
    public List<RunLogEntry> Warnings { get; set; } = [];
}

public sealed class RunLogEntry
{
    public long Frame { get; set; }
    public long Tick { get; set; }
    public string Level { get; set; } = "";
    public string Source { get; set; } = "";
    public string Category { get; set; } = "";
    public string Text { get; set; } = "";
    public string File { get; set; } = "";
    public int Line { get; set; }
}

public sealed class RunValidation
{
    /// <summary>False: the layers were off or are not installed, so 0 messages means nothing.</summary>
    public bool Enabled { get; set; }

    public int Errors { get; set; }
    public int Warnings { get; set; }
}

/// <summary>Managed allocations of the main thread after the warm-up.</summary>
public sealed class RunAllocations
{
    public int WarmupFrames { get; set; }

    /// <summary>Frames measured: after the warm-up, without the ones around a screenshot. 0 also when nothing asked for it.</summary>
    public int Frames { get; set; }

    public long Bytes { get; set; }
    public long WorstFrame { get; set; }
    public long WorstBytes { get; set; }

    /// <summary>With <c>--fail-on alloc</c>: the scopes that allocated in the worst frame, without the scopes inside them; most first.</summary>
    public List<RunAllocatingScope> Scopes { get; set; } = [];
}

public sealed class RunAllocatingScope
{
    public string Name { get; set; } = "";
    public long Bytes { get; set; }
}

public sealed class RunScreenshot
{
    public long Frame { get; set; }
    public string Path { get; set; } = "";
}

/// <summary>A file that was reloaded into the running game.</summary>
public sealed class RunReload
{
    public long Frame { get; set; }

    /// <summary>The next fixed step when it happened, as <c>--replay-input</c> counts them.</summary>
    public long Tick { get; set; }

    /// <summary>Its path in the project.</summary>
    public string Path { get; set; } = "";
}

public sealed class RunCheck
{
    public string Name { get; set; } = "";

    /// <summary>False when any call failed.</summary>
    public bool Passed { get; set; }

    /// <summary>The frame of the first failure, or of the first call.</summary>
    public long Frame { get; set; }

    public int Calls { get; set; }
}

public sealed class RunCounter
{
    public long Last { get; set; }
    public long Max { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)] // a game's value may be NaN: the report is written all the same
[JsonSerializable(typeof(RunReportFile))]
internal sealed partial class RunReportJsonContext : JsonSerializerContext;
