using System.Globalization;
using System.IO.Enumeration;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Testing;

namespace MainframeEngine.Cli;

/// <summary><c>mfe test</c> (issue #422): runs a game's scenarios one after another and judges each (docs/tools/scenario-tests.md).</summary>
internal static class TestCommand
{
    public const string Usage = """
        mfe test — run the game's scenarios and say what is not as it should be

          mfe test                                      Every Tests/Scenarios/*.mfscenario.json of the project
          mfe test "physics_*" menu                     Only these, by name
          mfe test menu --update                        Its pictures become the goldens of this machine's driver: look at each before committing

        A scenario names a scene, how long to run it, and what must hold: no errors, checks of the game, the most draw calls, pictures
        that look like their goldens in Tests/Scenarios/Goldens/<driver>/.

        Writes to --out (default artifacts/test in the project): results.json, junit.xml, and a folder for each scenario with its report,
        log and pictures; beside a picture that differs, .expected.png and .diff.png. Pictures that are not the golden's, or have none, are
        also in new-goldens/<driver>/, laid out as Tests/Scenarios/Goldens.

        Options: --project <dir>, --desktop <csproj> (default: the only *.Desktop.csproj in the project), --configuration <name>
        (default Debug), --no-build, --update, --require-goldens (a picture without a golden fails, for CI),
        --timeout <seconds> for each scenario (default 120), --out <dir>, --json (print results.json).

        Exit codes: 0 all passed, 1 one did not, 2 usage or a wrong scenario file, 65 the build failed.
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
        var configuration = command.Option("--configuration") ?? "Debug";
        var noBuild = command.Flag("--no-build");
        var json = command.Flag("--json");
        var mode = command.Flag("--update") ? GoldenMode.Update : GoldenMode.Compare;
        if (command.Flag("--require-goldens"))
            mode = mode == GoldenMode.Compare ? GoldenMode.Require : throw new UsageException("--update records what --require-goldens would miss: use one of them");
        var folder = Path.GetFullPath(command.Option("--out") ?? Path.Combine("artifacts", "test"), root);
        var timeout = command.Option("--timeout") ?? "120";
        if (!float.TryParse(timeout, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) || !(seconds > 0f) || seconds > 3600f)
            throw new UsageException("--timeout needs seconds above 0 and at most 3600");
        command.EnsureAllUsed();
        var runs = Select(root, command.Positionals)
            .Select(s => (Scenario: s, Folder: Path.Combine(folder, s.Name)))
            .Select(s => (s.Scenario, s.Folder, Arguments: Arguments(s.Scenario, s.Folder, timeout)))
            .ToList();

        if (!noBuild && !RunCommand.Build(root, desktop, configuration, error))
            return RunCommand.BuildFailed;

        var newGoldens = Path.Combine(folder, "new-goldens");
        if (Directory.Exists(newGoldens))
            Directory.Delete(newGoldens, recursive: true); // an earlier run's
        var results = new ScenarioResults();
        foreach (var (scenario, own, arguments) in runs)
        {
            var report = RunCommand.Play(root, desktop, configuration, arguments, own, seconds);
            var result = ScenarioJudge.Judge(scenario, report, own, mode);
            results.Scenarios.Add(result);
            results.Seconds += result.Seconds;
            results.Device ??= report.Device;
            CopyNewGoldens(result, report, newGoldens);
            if (!json)
                Print(result, output);
        }

        results.Seconds = Math.Round(results.Seconds, 3);
        results.Passed = results.Scenarios.TrueForAll(static s => s.Passed);
        var file = Path.Combine(folder, "results.json");
        File.WriteAllText(file, results.ToJson());
        results.WriteJUnit(Path.Combine(folder, "junit.xml"));
        if (json)
            output.WriteLine(results.ToJson());
        else
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{results.Scenarios.Count} scenarios, {results.Scenarios.Count(static s => !s.Passed)} failed, {results.Seconds:0} s{(results.Device is { } d ? $" on {d.Name} ({d.Driver})" : "")}: {file}"));
        return results.Passed ? 0 : 1;
    }

    /// <summary>The scenarios whose name fits one of <paramref name="names"/> (with * and ?), or all without any.</summary>
    internal static IReadOnlyList<Scenario> Select(string root, IReadOnlyList<string> names)
    {
        IReadOnlyList<Scenario> all;
        try
        {
            all = Scenario.FindAll(root);
        }
        catch (InvalidDataException e)
        {
            throw new InputException(e.Message);
        }

        if (all.Count == 0)
            throw new InputException($"{Path.Combine(root, Scenario.Folder)} has no *{FileExtensions.Scenario} file.");
        if (names.FirstOrDefault(n => !all.Any(s => FileSystemName.MatchesSimpleExpression(n, s.Name))) is { } unknown)
            throw new InputException($"no scenario is called '{unknown}'. There are: {string.Join(", ", all.Select(static s => s.Name))}");
        return names.Count == 0 ? all : [.. all.Where(s => names.Any(n => FileSystemName.MatchesSimpleExpression(n, s.Name)))];
    }

    /// <summary>The game's command line for a scenario; a wrong value is reported with the scenario's name, before anything runs.</summary>
    internal static List<string> Arguments(Scenario scenario, string folder, string timeout)
    {
        static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
        List<string> args = ["--frames", Text(scenario.Frames)];
        IEnumerable<string> failOn = scenario.Budget.Count > 0 ? scenario.FailOn.Append("budget").Distinct() : scenario.FailOn;
        args.AddRange(["--fail-on", failOn.Any() ? string.Join(',', failOn) : "none"]);
        if (scenario.Headless)
            args.Add("--headless");
        if (scenario.Scene is { } scene)
            args.AddRange(["--scene", scene]);
        if (scenario.Seed is { } seed)
            args.AddRange(["--seed", Text(seed)]);
        if (scenario.ReplayInput is { } replay)
            args.AddRange(["--replay-input", Path.GetFullPath(replay, Path.GetDirectoryName(scenario.FilePath)!)]);
        if (scenario.Budget.Count > 0)
            args.AddRange(["--budget", string.Join(',', scenario.Budget.Select(b => $"{b.Key}={Text(b.Value)}"))]);
        if (scenario.Screenshots.Count > 0)
            args.AddRange(["--screenshot-at", string.Join(',', scenario.Screenshots.Select(f => Text(f)))]);
        var game = RunCommand.GameArguments(new CommandLine(args, MfeCli.Flags), folder, timeout);
        try
        {
            GameHostOptions.Parse(game);
        }
        catch (ArgumentException e)
        {
            throw new InputException($"{scenario.FilePath}: {e.Message}");
        }

        if (scenario.Arguments.Count > 0)
            game.AddRange([GameHostOptions.UserArgsSeparator, .. scenario.Arguments]);
        return game;
    }

    // For a machine with another driver, which cannot record these itself: CI uploads the folder.
    private static void CopyNewGoldens(ScenarioResult result, RunReportFile report, string folder)
    {
        foreach (var picture in result.Pictures.Where(static p => p.Status is "different" or "noGolden"))
        {
            var target = Path.Combine(folder, report.Device!.Driver, result.Name, Path.GetFileName(picture.Golden));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(picture.Actual, target, overwrite: true);
        }
    }

    private static void Print(ScenarioResult result, TextWriter output)
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(result.Passed ? "ok    " : "FAILED")}  {result.Name,-28} {result.Seconds,6:0.0} s"));
        foreach (var failure in result.Failures)
            output.WriteLine($"        {failure}");
        foreach (var note in result.Notes)
            output.WriteLine($"        note: {note}");
    }
}
