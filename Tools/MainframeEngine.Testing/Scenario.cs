using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainframeEngine.Testing;

/// <summary>
/// One run of a game and what must be true of it: a <c>.mfscenario.json</c> file in the project's <see cref="Folder"/>
/// (docs/tools/scenario-tests.md#the-file). <c>mfe test</c> runs them.
/// </summary>
public sealed record Scenario
{
    public const int CurrentFormat = 1;

    /// <summary>Where a project keeps its scenarios.</summary>
    public const string Folder = "Tests/Scenarios";

    private const int MaxFrames = 1_000_000;

    /// <summary>The file's name without <see cref="FileExtensions.Scenario"/>.</summary>
    [JsonIgnore]
    public string Name { get; init; } = "";

    /// <summary>The file's full path.</summary>
    [JsonIgnore]
    public string FilePath { get; init; } = "";

    public int Format { get; init; } = CurrentFormat;

    /// <summary>What it is there to catch, for people.</summary>
    public string? Description { get; init; }

    /// <summary>The scene to start in; null for the project's main scene, or the one of <see cref="ReplayInput"/>.</summary>
    public string? Scene { get; init; }

    /// <summary>Updates to run, at 60 a second or the rate of <see cref="ReplayInput"/>.</summary>
    public int Frames { get; init; } = 60;

    /// <summary>The <see cref="GameRandom"/> seed; null for 1, or the seed of <see cref="ReplayInput"/>.</summary>
    public int? Seed { get; init; }

    /// <summary>An <c>.mfinput</c> file, relative to the scenario's.</summary>
    public string? ReplayInput { get; init; }

    /// <summary>Without a window or GPU, so without pictures.</summary>
    public bool Headless { get; init; }

    /// <summary>Frames whose picture must be the golden's.</summary>
    public IReadOnlyList<int> Screenshots { get; init; } = [];

    /// <summary>How far a picture may be from its golden.</summary>
    public PictureTolerance Tolerance { get; init; } = new();

    /// <summary>The conditions of <c>--fail-on</c> (docs/tools/run-reports.md#flags-of-the-game).</summary>
    public IReadOnlyList<string> FailOn { get; init; } = ["error", "check"];

    /// <summary>Names passed to <see cref="RunReport.Check"/> that must have been checked, and held.</summary>
    public IReadOnlyList<string> Checks { get; init; } = [];

    /// <summary>The most a counter of the report may reach in any frame.</summary>
    public IReadOnlyDictionary<string, long> Counters { get; init; } = new Dictionary<string, long>();

    /// <summary>The most the p95 frame times may be, in milliseconds: <c>cpu</c> and <c>gpu</c>.</summary>
    public IReadOnlyDictionary<string, double> Budget { get; init; } = new Dictionary<string, double>();

    /// <summary>The game's own arguments (after <c>++</c>).</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The scenarios of a project, by name.</summary>
    public static IReadOnlyList<Scenario> FindAll(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectDirectory);
        var folder = Path.GetFullPath(Folder, Path.GetFullPath(projectDirectory));
        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*" + FileExtensions.Scenario).Order(StringComparer.Ordinal).Select(Load)]
            : [];
    }

    /// <summary>Reads a scenario. Throws <see cref="InvalidDataException"/> with the file's name when something in it is wrong.</summary>
    public static Scenario Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        path = Path.GetFullPath(path);
        Scenario scenario;
        try
        {
            scenario = JsonSerializer.Deserialize(File.ReadAllBytes(path), ScenarioJsonContext.Default.Scenario)
                       ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        if (scenario.Problem() is { } problem)
            throw new InvalidDataException($"{path}: {problem}.");
        var file = Path.GetFileName(path);
        return scenario with { FilePath = path, Name = FileExtensions.Matches(file, FileExtensions.Scenario) ? file[..^FileExtensions.Scenario.Length] : file };
    }

    private string? Problem()
    {
        if (Format != CurrentFormat)
            return $"format {Format} is not one this engine reads ({CurrentFormat})";
        if (Frames is < 1 or > MaxFrames)
            return $"\"frames\" must be 1 to {MaxFrames}";
        if (Headless && Screenshots.Count > 0)
            return "a headless run has no pictures: remove \"headless\" or \"screenshots\"";
        if (Screenshots.Any(f => f < 1 || f > Frames))
            return $"\"screenshots\" must be frames from 1 to \"frames\" ({Frames})";
        if (Tolerance.Channel is < 0 or > 255 || Tolerance.Percent is not (>= 0 and < 100))
            return "\"tolerance\" needs a \"channel\" of 0 to 255 and a \"percent\" from 0 to under 100";
        return Budget.Keys.FirstOrDefault(static k => k is not ("cpu" or "gpu")) is { } unknown ? $"\"budget\" knows cpu and gpu, not '{unknown}'" : null;
    }
}

/// <summary>A pixel differs when a channel differs by more than <see cref="Channel"/>; <see cref="Percent"/> of the pixels may.</summary>
public sealed record PictureTolerance
{
    public int Channel { get; init; } = ImageComparison.DefaultChannelTolerance;
    public double Percent { get; init; } = ImageComparison.DefaultMaxDifferingPercent;
}
