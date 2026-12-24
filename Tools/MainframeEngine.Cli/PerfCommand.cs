using System.Globalization;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Testing;

namespace MainframeEngine.Cli;

/// <summary><c>mfe perf</c> (issue #422): times scenarios on this machine against a recorded baseline (docs/tools/perf-runs.md).</summary>
internal static class PerfCommand
{
    public const string Usage = """
        mfe perf — is the game slower than it was?

          mfe perf city                 Runs the scenario five times and compares its frame times with this machine's baseline
          mfe perf                      Every scenario that has a baseline of some machine
          mfe perf city --update        Records them as the baseline

        The baseline is Tests/Scenarios/perf-baseline.json, with a part for each device. It compares the median of the runs: cpu and gpu, p50 and p95.
        Close other programs first, and compare only builds of the same configuration.

        Writes to --out (default artifacts/perf in the project): perf.json, and the report of each run.

        Options: --runs <n> (default 5), --tolerance <percent> (default 10), --configuration <name> (default Release), --project <dir>,
        --desktop <csproj>, --no-build, --update, --timeout <seconds> for each run (default 120), --out <dir>, --json (print perf.json).

        Exit codes: 0 no slower, or no baseline to say so; 1 slower, or a run failed; 2 usage; 65 the build failed.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0 && args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return 0;
        }

        var command = new CommandLine(args, MfeCli.Flags);
        var root = MfeProject.FindRoot(command.Option("--project"));
        var desktop = command.Option("--desktop") is { } given ? Path.GetFullPath(given, root) : BaselineCommand.FindDesktop(root);
        var configuration = command.Option("--configuration") ?? "Release";
        var noBuild = command.Flag("--no-build");
        var json = command.Flag("--json");
        var update = command.Flag("--update");
        var folder = Path.GetFullPath(command.Option("--out") ?? Path.Combine("artifacts", "perf"), root);
        var (timeout, seconds) = RunCommand.Timeout(command);
        var count = (int)Number(command, "--runs", 5, 1, 100);
        var tolerance = Number(command, "--tolerance", PerfJudge.DefaultTolerancePercent, 0, 1000);
        command.EnsureAllUsed();
        var baselinePath = Path.Combine(root, Scenario.Folder, PerfBaseline.FileName);
        var baseline = PerfBaseline.Load(baselinePath);
        var scenarios = TestCommand.Select(root, command.Positionals);
        if (command.Positionals.Count == 0)
        {
            var recorded = baseline.Devices.Values.SelectMany(static d => d.Scenarios.Keys).ToHashSet(StringComparer.Ordinal);
            scenarios = [.. scenarios.Where(s => recorded.Contains(s.Name))];
            if (scenarios.Count == 0)
                throw new UsageException($"{baselinePath} has no scenario yet: name the ones to time");
        }

        // Only the time of a frame: no pictures, and what else must hold is mfe test's.
        var runs = scenarios.Select(s => (Scenario: s, Arguments: Enumerable.Range(1, count).Select(run =>
        {
            var own = Path.Combine(folder, s.Name, run.ToString(CultureInfo.InvariantCulture));
            return (Folder: own, Arguments: TestCommand.Arguments(s with { Screenshots = [], Budget = new Dictionary<string, double>() }, own, timeout, "--no-vsync"));
        }).ToList())).ToList();

        if (!noBuild && !RunCommand.Build(root, desktop, configuration, error))
            return RunCommand.BuildFailed;

        var results = new PerfResults { Configuration = configuration, Runs = count, TolerancePercent = tolerance };
        foreach (var (scenario, each) in runs)
        {
            var reports = new List<RunReportFile>();
            foreach (var (own, arguments) in each)
            {
                reports.Add(RunCommand.Play(root, desktop, configuration, arguments, own, seconds));
                if (reports[^1].Exit.Code != 0)
                    break;
            }

            results.Commit = reports[0].Commit;
            var result = PerfJudge.Judge(scenario, reports, baseline, configuration, tolerance);
            results.Scenarios.Add(result);
            if (update && result.Verdict != "failed")
                PerfJudge.Record(baseline, result, configuration, reports[0].Commit);
            if (!json)
                Print(result, output);
        }

        results.Passed = results.Scenarios.TrueForAll(s => s.Verdict != "failed" && (update || s.Verdict != "slower"));
        var file = Path.Combine(folder, "perf.json");
        File.WriteAllText(file, results.ToJson());
        if (update)
            baseline.Save(baselinePath);
        output.WriteLine(json ? results.ToJson() : update ? $"Recorded in {baselinePath}" : file);
        return results.Passed ? 0 : 1;
    }

    private static double Number(CommandLine command, string name, double fallback, double least, double most)
    {
        if (command.Option(name) is not { } text)
            return fallback;
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value >= least && value <= most
            ? value
            : throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{name} needs a number from {least} to {most}"));
    }

    private static void Print(PerfResult result, TextWriter output)
    {
        output.WriteLine($"{result.Name}: {result.Verdict}, on {result.Device}{(result.Detail is { } detail ? $". {detail}" : "")}");
        foreach (var metric in result.Metrics)
        {
            var before = metric.BaselineMs is { } ms ? string.Create(CultureInfo.InvariantCulture, $"  was {ms,7:0.00}  {metric.ChangePercent,6:+0.0;-0.0;0.0}%  {metric.Verdict}") : "";
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {metric.Name} ms {metric.Ms,7:0.00}{before}  (runs {metric.Runs.Min():0.00} to {metric.Runs.Max():0.00})"));
        }
    }
}
