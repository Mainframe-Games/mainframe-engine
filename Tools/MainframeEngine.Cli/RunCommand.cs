using System.Diagnostics;
using System.Globalization;
using MainframeEngine.Cli.Upgrade;

namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe run</c> (issue #420): builds a game, runs it with a report and prints what happened. The exit code is the run's
/// (docs/tools/run-reports.md#exit-codes).
/// </summary>
internal static class RunCommand
{
    public const string Usage = """
        mfe run — build the game, run it, and say whether it worked

          mfe run                                       600 frames of the main scene, hidden, at a fixed 60 updates a second
          mfe run --scene Assets/Scenes/Level.mfscene --frames 900 --screenshot-at 60,900
          mfe run --headless --fail-on error,check,alloc
          mfe run --json ++ --level 3                   Everything after ++ is the game's own

        Writes to --out (default artifacts/run in the project): report.json, log.jsonl, console.txt and screenshots/.

        Options: --project <dir>, --desktop <csproj> (default: the only *.Desktop.csproj in the project), --configuration <name>
        (default Debug; time frames in Release), --no-build, --scene <path>, --frames <n> (default 600), --seed <n> (default 1),
        --replay-input <file.mfinput> (brings its own scene, seed and update rate), --record-input <file.mfinput>
        (what is pressed, and the state after each tick, to replay against), --screenshot-at <frames>, --headless (no window or GPU),
        --fail-on <list> (error, warning, validation, alloc, budget, check, divergence, or none; default error,check),
        --debug-port <n> (0 takes a free one: mfe debug then talks to the running game), --frames 0 (until the game quits; an hour
        at most, unless --timeout says otherwise), --watch-code (a saved source file reloads the code in the running game), --budget cpu=<ms>,gpu=<ms>, --timeout <seconds> (default 120), --out <dir>, --json (print the report).
        The game gets an empty user-data folder, so it starts without saves or settings.

        Exit codes: 0 ok, 1 the run could not start, 2 a --fail-on condition, 3 a failed check, 4 --timeout, 5 a replay that
        diverged from its recording (--fail-on divergence), 64 usage,
        65 the build failed, 70 crash, others from the game.
        """;

    internal const int BuildFailed = 65;
    private const int ConsoleTailLines = 15;

    /// <summary>What the game may take past its own timeout (which ends a hung main thread) before it is killed from here.</summary>
    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(30);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0 && args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return 0;
        }

        try
        {
            return RunGame(args, output, error);
        }
        catch (Exception e) when (e is UsageException or InputException)
        {
            error.WriteLine($"mfe: {e.Message}");
            error.WriteLine("Run 'mfe run help' for usage.");
            return (int)ExitCode.BadCommandLine; // not mfe's usual 2: that is a --fail-on condition here
        }
    }

    private static int RunGame(string[] args, TextWriter output, TextWriter error)
    {
        var split = Array.IndexOf(args, GameHostOptions.UserArgsSeparator);
        var command = new CommandLine(split < 0 ? args : args[..split], MfeCli.Flags);
        var root = MfeProject.FindRoot(command.Option("--project"));
        var desktop = command.Option("--desktop") is { } given ? Path.GetFullPath(given, root) : BaselineCommand.FindDesktop(root);
        var configuration = command.Option("--configuration") ?? "Debug";
        var noBuild = command.Flag("--no-build");
        var json = command.Flag("--json");
        var folder = Path.GetFullPath(command.Option("--out") ?? Path.Combine("artifacts", "run"), root);
        var (timeout, seconds) = Timeout(command, without: Endless(command) ? "3600" : "120");
        var gameArgs = GameArguments(command, folder, timeout);
        command.EnsureAllUsed();
        if (command.Positionals.Count > 0)
            throw new UsageException($"unexpected argument '{command.Positionals[0]}'");
        try
        {
            GameHostOptions.Parse(gameArgs); // a wrong value is reported before the build
        }
        catch (ArgumentException e)
        {
            throw new UsageException(e.Message);
        }

        if (split >= 0)
            gameArgs.AddRange(args[split..]);

        if (!noBuild && !Build(root, desktop, configuration, error))
            return BuildFailed;
        var report = Play(root, desktop, configuration, gameArgs, folder, seconds);
        if (json)
            output.WriteLine(File.ReadAllText(Path.Combine(folder, "report.json")));
        else
            Print(report, folder, output);
        return report.Exit.Code;
    }

    /// <summary><c>--timeout</c>, as text for the game and as a number.</summary>
    internal static (string Text, float Seconds) Timeout(CommandLine command, string without = "120")
    {
        var text = command.Option("--timeout") ?? without;
        return float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0f and <= 3600f
            ? (text, seconds)
            : throw new UsageException("--timeout needs seconds above 0 and at most 3600");
    }

    // --frames 0: somebody else ends the run, with mfe debug run.quit.
    private static bool Endless(CommandLine command) => command.Option("--frames") == "0";

    internal static bool Build(string root, string desktop, string configuration, TextWriter error)
    {
        var build = Start(["build", desktop, "-c", configuration, "-nologo", "-v", "q"], root, null, TimeSpan.FromMinutes(30));
        if (build.ExitCode == 0)
            return true;
        error.WriteLine(build.Output);
        error.WriteLine($"mfe: {Path.GetFileName(desktop)} did not build.");
        return false;
    }

    /// <summary>Runs the built game with <see cref="GameArguments"/> of the same folder, and reads its report.</summary>
    internal static RunReportFile Play(string root, string desktop, string configuration, List<string> gameArgs, string folder, float timeoutSeconds)
    {
        var reportPath = Path.Combine(folder, "report.json");
        Clear(folder);
        var userData = Directory.CreateTempSubdirectory("mfe-run-user").FullName;
        var game = Start(["run", "--no-build", "-c", configuration, "--project", desktop, "--", .. gameArgs], root, userData, TimeSpan.FromSeconds(timeoutSeconds) + KillGrace);
        File.WriteAllText(Path.Combine(folder, "console.txt"), game.Output);
        var report = File.Exists(reportPath) ? RunReportFile.Load(reportPath) : WithoutReport(game, gameArgs, reportPath);
        if (report.Exit.Reason != "crash")
            Directory.Delete(userData, recursive: true); // a crash report is in there
        return report;
    }

    internal static List<string> GameArguments(CommandLine command, string folder, string timeout)
    {
        List<string> args =
        [
            "--no-log-file", "--timeout", timeout,
            "--report", Path.Combine(folder, "report.json"), "--log-json", Path.Combine(folder, "log.jsonl"),
        ];
        if (!Endless(command))
            args.AddRange(["--max-frames", command.Option("--frames") ?? "600"]);
        if (command.Option("--debug-port") is { } port)
            args.AddRange(["--debug-port", port]);
        if (command.Flag("--watch-code"))
            args.Add("--watch-code");
        args.Add(command.Flag("--headless") ? "--headless" : "--hidden");
        if ((command.Option("--fail-on") ?? "error,check") is var failOn and not "none")
            args.AddRange(["--fail-on", failOn]);
        if (command.Option("--scene") is { } scene)
            args.AddRange(["--scene", scene]);
        var seed = command.Option("--seed");
        if (command.Option("--replay-input") is { } replay)
        {
            args.AddRange(["--replay-input", Path.GetFullPath(replay)]);
            if (seed is not null)
                args.AddRange(["--seed", seed]);
        }
        else
        {
            args.AddRange(["--fixed-fps", "60", "--seed", seed ?? "1"]);
        }

        if (command.Option("--record-input") is { } record)
            args.AddRange(["--record-input", Path.GetFullPath(record)]);
        if (command.Option("--budget") is { } budget)
            args.AddRange(["--budget", budget]);
        if (command.Option("--screenshot-at") is { } frames)
            args.AddRange(["--screenshot-at", frames, "--screenshot-dir", Path.Combine(folder, "screenshots")]);
        return args;
    }

    // Only what an earlier run wrote: the folder may hold other files.
    internal static void Clear(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var name in (string[])["report.json", "log.jsonl", "console.txt", DebugClient.FileName])
            File.Delete(Path.Combine(folder, name));
        var screenshots = Path.Combine(folder, "screenshots");
        if (Directory.Exists(screenshots))
            foreach (var old in Directory.GetFiles(screenshots, "frame-*.png"))
                File.Delete(old);
    }

    // The process ended before it could report: a native fault, a kill, or an exit the host never saw.
    private static RunReportFile WithoutReport(GameRun game, List<string> gameArgs, string path)
    {
        var code = game.Killed ? (int)ExitCode.TimedOut
            : game.ExitCode == (int)ExitCode.BadCommandLine ? game.ExitCode
            : (int)ExitCode.Crashed;
        var ended = game.Killed ? "It did not end by itself and was killed." : $"The process ended with {ExitCodes.Describe(game.ExitCode)} and wrote no report.";
        var tail = string.Join('\n', game.Output.TrimEnd().Split('\n').TakeLast(ConsoleTailLines));
        var report = new RunReportFile
        {
            Engine = EngineInfo.Version,
            Commit = EngineInfo.Commit,
            Arguments = gameArgs,
            Started = game.Started,
            Seconds = Math.Round(game.Seconds, 3),
            Exit = new RunExit
            {
                Code = code,
                Reason = game.Killed ? "timeout" : code == (int)ExitCode.BadCommandLine ? "commandLine" : "crash",
                Detail = $"{ended}\n{tail}",
            },
        };
        report.Save(path);
        return report;
    }

    internal static void Print(RunReportFile report, string folder, TextWriter output)
    {
        var exit = report.Exit;
        string Line(FormattableString text) => FormattableString.Invariant(text);
        output.WriteLine(Line($"{(exit.Code == 0 ? "OK" : "FAILED")}: {exit.Reason}{(exit.Condition is { } c ? " " + c : "")} (exit code {exit.Code}), {report.Frames} frames in {report.Seconds:0.0} s"));
        if (exit.Code != 0)
        {
            var where = exit.File is { Length: > 0 } file ? $" ({file}:{exit.Line})" : "";
            output.WriteLine(Line($"  frame {exit.Frame}: {exit.Detail}{where}"));
        }

        if (report.Replay is { } replay)
            output.WriteLine(replay.DivergedAt is { } tick
                ? Line($"  replay  not the recorded run from tick {tick} on ({replay.Hashes - 1} state hashes matched before)")
                : Line($"  replay  the same as recorded: {replay.Hashes} state hashes match"));
        if (report.Timings is { } timings)
        {
            output.WriteLine(Line($"  cpu ms  p50 {timings.Cpu.P50:0.00}  p95 {timings.Cpu.P95:0.00}  p99 {timings.Cpu.P99:0.00}  max {timings.Cpu.Max:0.00}"));
            if (timings.Gpu is { } gpu)
                output.WriteLine(Line($"  gpu ms  p50 {gpu.P50:0.00}  p95 {gpu.P95:0.00}  p99 {gpu.P99:0.00}  max {gpu.Max:0.00}"));
        }

        foreach (var budget in report.Budgets)
            output.WriteLine(Line($"  budget  {(budget.Passed ? "held" : "BROKEN")}: {budget.Name} p95 {(budget.P95 is { } p95 ? p95.ToString("0.00", CultureInfo.InvariantCulture) : "not measured")}, limit {budget.LimitMs:0.##} ms"));

        foreach (var scope in report.Allocations.Scopes)
            output.WriteLine(Line($"  alloc   {scope.Bytes} bytes in '{scope.Name}' (frame {report.Allocations.WorstFrame})"));
        output.WriteLine(Line($"  log     {report.Log.ErrorCount} errors, {report.Log.WarningCount} warnings"));
        foreach (var check in report.Checks)
            output.WriteLine(Line($"  check   {(check.Passed ? "passed" : "FAILED")}: {check.Name} (frame {check.Frame})"));
        foreach (var (name, value) in report.Values)
            output.WriteLine(Line($"  value   {name} = {value}"));
        foreach (var shot in report.Screenshots)
            output.WriteLine(Line($"  shot    {shot.Path}"));
        if (report.CrashReport is { } crash)
            output.WriteLine($"  crash   {crash}");
        output.WriteLine($"  report  {Path.Combine(folder, "report.json")}");
    }

    internal sealed record GameRun(int ExitCode, bool Killed, string Output, DateTime Started, double Seconds);

    internal static GameRun Start(string[] arguments, string directory, string? userData, TimeSpan limit)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        if (userData is not null)
            start.Environment[UserDataPaths.OverrideVariable] = userData;
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        var text = new System.Text.StringBuilder();
        void Append(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not null)
                lock (text)
                    text.AppendLine(e.Data);
        }

        var started = DateTime.UtcNow;
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += Append;
        process.ErrorDataReceived += Append;
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InputException("dotnet is not on the PATH.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var killed = !process.WaitForExit(limit);
        if (killed)
            process.Kill(entireProcessTree: true);
        process.WaitForExit();
        lock (text)
            return new GameRun(process.ExitCode, killed, text.ToString(), started, (DateTime.UtcNow - started).TotalSeconds);
    }
}
