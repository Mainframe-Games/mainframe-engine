using MainframeEngine.Cli;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Profiling;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Replay;

/// <summary>A recording holds the hash of the game's state before every tick, and a replay compares (issue #421).</summary>
[Collection(nameof(SerialProfiler))] // the run being watched and GameRandom are process-wide
public sealed class ReplayDivergenceTests : IDisposable
{
    private struct Walker
    {
        public float At;
        public int Steps;
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("mf-divergence-").FullName;

    public void Dispose()
    {
        RunSession.Current?.Abandon();
        Directory.Delete(_folder, recursive: true);
    }

    private string File(string name) => Path.Combine(_folder, name);

    // Thirty ticks of a walker that draws a random number each step; it stumbles before tick `stumble`.
    private static (int Exit, RunReportFile Report) Run(int stumble, params string[] args)
    {
        var settings = new ProjectSettings { Name = "DivergenceTest" };
        settings.Audio.Enabled = false;
        settings.Window.MaxFps = 1000;
        settings.Input.AddAction("jump");
        var options = GameHostOptions.Parse(["--headless", "--max-frames", "30", "--timeout", "60", .. args]).WithInputReplay();
        var run = RunSession.Begin(options, args)!;
        int exit;
        using (var host = new HeadlessHost(settings, options))
        {
            var walker = host.Tree.World.Spawn(new Walker());
            host.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, world =>
            {
                ref var it = ref world.Get<Walker>(walker);
                it.At += GameRandom.NextSingle();
                if (host.Tree.Input.IsActionPressed("jump"))
                    it.At += 10;
                if (++it.Steps == stumble)
                    it.At += 1e-3f;
            }));
            exit = (int)host.Run();
            run.Collect();
        }

        return (run.End(exit), run.Report);
    }

    private string Recorded()
    {
        var script = File("script.mfinput");
        System.IO.File.WriteAllText(script, """
            {"format":1,"project":"T","scene":"","fixedFps":60,"seed":7}
            {"tick":12,"action":"jump","hold":3}

            """);
        Assert.Equal(0, Run(0, "--replay-input", script, "--record-input", File("recorded.mfinput")).Exit);
        return File("recorded.mfinput");
    }

    [Fact]
    public void AReplayRecordedAgainHasItsEventsAndAHashForEveryTick()
    {
        var replay = InputReplay.Load(Recorded());

        Assert.Equal((2, 14 + 1L, 7), (replay.Count, replay.LastTick, replay.Header.Seed));
        Assert.Equal(Enumerable.Range(0, 30).Select(static tick => (long)tick), replay.Hashes.Keys.Order());
        Assert.Equal(30, replay.Hashes.Values.Distinct().Count());
    }

    [Fact]
    public void ReplayIsRepeatable()
    {
        var (exit, report) = Run(0, "--replay-input", Recorded(), "--fail-on", "divergence");

        Assert.Equal((0, 30, null), (exit, report.Replay!.Hashes, report.Replay.DivergedAt));
    }

    [Fact]
    public void ReplayReportsFirstDivergence()
    {
        var recorded = Recorded();
        var (exit, report) = Run(20, "--replay-input", recorded, "--fail-on", "divergence");

        Assert.Equal((5, "failOn", "divergence"), (exit, report.Exit.Reason, report.Exit.Condition));
        Assert.Equal(20, report.Replay!.DivergedAt); // the twentieth step is tick 19: the state before 20 has it
        Assert.Equal(21, report.Replay.Hashes);
        Assert.Contains("tick 20", report.Exit.Detail, StringComparison.Ordinal);

        // Without the condition the run goes on: a game that was fixed is to differ from the recording of its bug.
        (exit, report) = Run(20, "--replay-input", recorded);
        Assert.Equal((0, 20L), (exit, report.Replay!.DivergedAt));
        Assert.Single(report.Log.Warnings, static warning => warning.Text.Contains("mfe replay bisect", StringComparison.Ordinal));

        // A random number too many shows at once.
        GameRandom.Seed = 1;
        Assert.Equal(0, Run(0, "--replay-input", recorded, "--seed", "8").Report.Replay!.DivergedAt);
    }

    [Fact]
    public void AReplayWithoutHashesDoesNotPassTheCondition()
    {
        var script = File("plain.mfinput");
        System.IO.File.WriteAllText(script, """{"format":1,"fixedFps":60,"seed":7}""");
        Assert.Equal(5, Run(0, "--replay-input", script, "--fail-on", "divergence").Exit);
    }

    [Fact]
    public void TheStatesOfTwoRunsNameWhatDiffers()
    {
        var recorded = Recorded();
        Run(0, "--replay-input", recorded, "--state-at", "20", "--state-out", File("a.jsonl"));
        Run(20, "--replay-input", recorded, "--state-at", "20", "--state-out", File("b.jsonl"));

        var difference = Assert.Single(ReplayCommands.Compare(System.IO.File.ReadLines(File("a.jsonl")), System.IO.File.ReadLines(File("b.jsonl"))));
        Assert.Equal("Walker", difference.Component);
        Assert.Equal("At", Assert.Single(difference.Fields).Field);
        Assert.Empty(ReplayCommands.Compare(System.IO.File.ReadLines(File("a.jsonl")), System.IO.File.ReadLines(File("a.jsonl"))));
        Assert.Equal(20, ReplayCommands.FirstDifference(
            InputReplay.Load(recorded).Hashes, new Dictionary<long, ulong>(InputReplay.Load(recorded).Hashes) { [20] = 1, [25] = 1 }));
    }
}
