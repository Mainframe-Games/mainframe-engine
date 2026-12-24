using System.Text.Json;
using MainframeEngine.Tests.Crash;

namespace MainframeEngine.Tests.Runs;

/// <summary>Run reports end to end (docs/tools/run-reports.md): the fixture game in its own process, its exit code and its files.</summary>
public sealed class RunReportProcessTests : IDisposable
{
    private readonly CrashProcessTests.Game _game = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("mf-run-report-").FullName;

    private string Report => Path.Combine(_folder, "report.json");

    public void Dispose()
    {
        _game.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private (CrashProcessTests.Run Run, RunReportFile Report) Start(string kind, params string[] flags)
    {
        var run = _game.Start(kind, null, ["--report", Report, .. flags]);
        Assert.True(File.Exists(Report), run.Output);
        var report = RunReportFile.Load(Report);
        return (run, report);
    }

    [Fact]
    public void RunReportFailsOnFirstError()
    {
        var log = Path.Combine(_folder, "log.jsonl");
        var (run, report) = Start("error", "--fail-on", "error", "--log-json", log);

        Assert.True(run.ExitCode == (int)ExitCode.ConditionFailed, run.Output);
        Assert.Equal(("failOn", "error", "Something is wrong."), (report.Exit.Reason, report.Exit.Condition, report.Exit.Detail));
        Assert.Equal(3, report.Exit.Frame); // the third physics step, one a frame
        Assert.EndsWith("Program.cs", report.Exit.File, StringComparison.Ordinal);
        Assert.True(report.Exit.Line > 0);
        Assert.Equal(1, report.Log.ErrorCount);
        Assert.InRange(report.Frames, 3, 4); // ended there, not at --max-frames

        // The same line in the JSON log, which every line of is an object.
        var lines = File.ReadAllLines(log).Select(l => JsonElement.Parse(l)).ToList();
        var error = Assert.Single(lines, l => l.GetProperty("level").GetString() == "Error");
        Assert.Equal(3, error.GetProperty("frame").GetInt64());
        Assert.Equal("Fixture", error.GetProperty("category").GetString());
        Assert.Equal(report.Exit.Line, error.GetProperty("line").GetInt32());
    }

    [Fact]
    public void ARunThatWorksReportsItsFrames()
    {
        var (run, report) = Start("none", "--budget", "cpu=1000", "--fail-on", "error,budget");

        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Equal(("maxFrames", 20L), (report.Exit.Reason, report.Frames));
        Assert.Equal("CrashFixture", report.Project);
        Assert.InRange(report.Timings!.Frames, 19, 20); // the last frame may end after the host stopped
        Assert.InRange(report.Timings.Cpu.P95, report.Timings.Cpu.P50, report.Timings.Cpu.Max);
        Assert.Contains(report.Timings.Markers, m => m.Name == "Tree.Tick");
        Assert.True(Assert.Single(report.Budgets).Passed);
        Assert.Contains("Nodes", report.Counters.Keys);
    }

    [Fact]
    public void AFailedCheckEndsTheRunWithItsOwnCode()
    {
        var (run, report) = Start("check", "--fail-on", "check");

        Assert.True(run.ExitCode == (int)ExitCode.CheckFailed, run.Output);
        Assert.Equal([("holds", true), ("does not hold", false)], report.Checks.Select(c => (c.Name, c.Passed)));
        Assert.Equal(12.5, report.Values["score"]);

        (run, report) = Start("check"); // without --fail-on it is only reported
        Assert.Equal(0, run.ExitCode);
        Assert.False(report.Checks[1].Passed);
    }

    [Fact]
    public void AHungRunEndsAtItsTimeout()
    {
        var (run, report) = Start("hang", "--timeout", "3");

        Assert.True(run.ExitCode == (int)ExitCode.TimedOut, run.Output);
        Assert.Equal(("timeout", 3L), (report.Exit.Reason, report.Exit.Frame));
    }

    [Fact]
    public void ACrashIsReportedWithItsFolder()
    {
        var (run, report) = Start("managed", "--fail-on", "error");

        Assert.True(run.ExitCode == (int)ExitCode.Crashed, run.Output);
        Assert.Equal("crash", report.Exit.Reason);
        Assert.Contains("The fixture failed in OnPhysicsProcess.", report.Exit.Detail, StringComparison.Ordinal);
        Assert.True(Directory.Exists(report.CrashReport), report.CrashReport);

        (_, report) = Start("thread"); // the runtime ends the process, with the report written before
        Assert.Equal(("crash", (int)ExitCode.Crashed), (report.Exit.Reason, report.Exit.Code));
        Assert.Contains("worker thread failed", report.Exit.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGamesOwnCodePassesThrough()
    {
        var (run, report) = Start("quit", "--fail-on", "error");

        Assert.True(run.ExitCode == 42, run.Output);
        Assert.Equal(("quit", 42), (report.Exit.Reason, report.Exit.Code));
    }

    [Fact]
    public void AStartThatFailsAndABadCommandLineHaveTheirCodes()
    {
        var (run, report) = Start("none", "--scene", "Assets/Scenes/nope.mfscene", "--fail-on", "error");
        Assert.True(run.ExitCode == (int)ExitCode.Error, run.Output);
        Assert.Equal("startFailed", report.Exit.Reason);
        Assert.NotNull(report.Exit.Detail);

        Assert.Equal((int)ExitCode.BadCommandLine, _game.Start("none", null, "--fail-on", "nonsense").ExitCode);
    }

    [Fact]
    public void TheJsonLogOnStdoutIsAlone()
    {
        var run = _game.Start("none", null, "--log-json", "-");

        // Both streams are captured together: the JSON lines are whole, and the console's text went to stderr.
        Assert.Contains(run.Output.Split('\n'), l => l.StartsWith("{\"t\":", StringComparison.Ordinal) && l.Contains("Crasher ready", StringComparison.Ordinal));
        Assert.Contains("[INFO]  Fixture: Crasher ready", run.Output, StringComparison.Ordinal);
    }
}
