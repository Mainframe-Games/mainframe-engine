using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Profiling;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Runs;

/// <summary>The parts of a watched run in this process: options, percentiles, the JSON sink and the 0-byte rule.</summary>
[Collection(nameof(SerialProfiler))] // RunSession.Current and the profiler are process-wide
public sealed class RunReportTests : IDisposable
{
    public RunReportTests() => Profiler.ResetForTests();

    public void Dispose()
    {
        RunSession.Current?.Abandon();
        Profiler.ResetForTests();
    }

    [Fact]
    public void FlagsParse()
    {
        var options = GameHostOptions.Parse(["--report", "r.json", "--fail-on", "error,alloc", "--timeout", "2.5", "--budget", "cpu=8.3,gpu=4", "--log-json", "-", "--max-frames", "5000"]);
        Assert.Equal(("r.json", RunConditions.Error | RunConditions.Alloc, 2.5f, 8.3f, 4f, "-"),
            (options.ReportPath, options.FailOn, options.TimeoutSeconds, options.BudgetCpuMs, options.BudgetGpuMs, options.LogJsonPath));
        var engine = options.Apply(new EngineOptions { GameName = "T" });
        Assert.True(engine.Profiler.RecordFromStart);
        Assert.True(engine.Profiler.HistoryFrames >= 5000); // the whole run is summarised
        Assert.True(GameHostOptions.Parse(["--fail-on", "validation"]).Apply(new EngineOptions { GameName = "T", EnableValidation = false }).EnableValidation);
        Assert.False(new GameHostOptions().IsWatched);
    }

    [Theory]
    [InlineData("--fail-on", "nope")]
    [InlineData("--fail-on", "budget")]
    [InlineData("--timeout", "0")]
    [InlineData("--budget", "cpu")]
    [InlineData("--budget", "cpu=0")]
    [InlineData("--budget", "ram=3")]
    [InlineData("--headless", "--fail-on", "validation")]
    [InlineData("--headless", "--budget", "gpu=8")]
    [InlineData("--fail-on", "divergence")]
    [InlineData("--state-at", "3")]
    [InlineData("--state-out", "a.jsonl")]
    public void WrongFlagsAreRejected(params string[] args) => Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(args));

    [Fact]
    public void PercentilesAreByNearestRank()
    {
        var result = RunFrames.Percentiles([.. Enumerable.Range(1, 200).Reverse().Select(i => (double)i)], new RunPercentiles());
        Assert.Equal((100.0, 190.0, 198.0, 200.0), (result.P50, result.P95, result.P99, result.Max));
        result = RunFrames.Percentiles([7], new RunPercentiles());
        Assert.Equal((7.0, 7.0, 7.0), (result.P50, result.P95, result.Max));
    }

    [Fact]
    public void LoadingFramesHaveNoNumber()
    {
        var frames = new RunFrames();
        frames.Update(loading: true, 1, 0);
        frames.Update(loading: false, 2, 1);
        frames.Update(loading: false, 3, 2);
        frames.Update(loading: true, 4, 2);
        frames.Update(loading: false, 6, 3);
        Assert.Equal([0L, 1, 2, 0, 0, 3, 4], Enumerable.Range(1, 7).Select(n => frames.FrameOf(n)));
    }

    [Fact]
    public void TheJsonSinkWritesWholeLinesFromManyThreadsAndSaysWhatItDropped()
    {
        var stream = new MemoryStream();
        using (var sink = new JsonLinesLogSink(stream, capacity: 16))
        {
            Parallel.For(0, 4000, i => sink.Write(new LogEntry(Log.Level.Info, DateTime.UnixEpoch, "T", $"\"{i}\"\nü", "M", "F.cs", i)));
            sink.Flush();
            sink.Write(new LogEntry(Log.Level.Error, DateTime.UnixEpoch, "", "last", "M", "F.cs", 1));
        }

        var lines = System.Text.Encoding.UTF8.GetString(stream.ToArray()).TrimEnd('\n').Split('\n').Select(l => JsonElement.Parse(l)).ToList();
        var dropped = lines.Sum(l => l.TryGetProperty("dropped", out var n) ? n.GetInt64() : 0);
        var written = lines.Where(l => l.TryGetProperty("text", out _)).ToList();
        Assert.Equal(4001, dropped + written.Count);
        Assert.Equal("last", written[^1].GetProperty("text").GetString());
        Assert.Equal(written.Count, written.Select(l => l.GetProperty("text").GetString()).Distinct().Count());
    }

    [Fact]
    public void WatchingAndJsonLoggingAllocateNothing()
    {
        var run = RunSession.Begin(new GameHostOptions { FailOn = RunConditions.Error | RunConditions.Alloc | RunConditions.Validation }, [])!;
        using var tree = new TreeScope();
        run.Attach(tree.Tree, "T", new VulkanValidationLog { IsEnabled = true });
        Profiler.Acquire(); // frames are measured
        using var sink = new JsonLinesLogSink(Stream.Null, capacity: 1 << 14);
        var entry = new LogEntry(Log.Level.Info, DateTime.UnixEpoch, "T", "text", "M", "F.cs", 1);
        run.Update(loading: false);
        sink.Write(entry);

        var bytes = AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                run.Update(loading: false);
                sink.Write(entry);
            }
        });

        Assert.Equal(0, bytes);
        Assert.Equal(0, sink.DroppedCount);
    }

    [Fact]
    public void AllocationsAfterTheWarmUpEndTheRunAndAShortRunDoesNotPass()
    {
        var settings = new ProjectSettings { Name = "RunTest" };
        settings.Audio.Enabled = false;
        var options = new GameHostOptions { MaxFrames = 200, FixedFps = 1000, FailOn = RunConditions.Alloc };
        settings.Window.MaxFps = 1000;
        var run = RunSession.Begin(options, [])!;
        using (var host = new HeadlessHost(settings, options))
        {
            host.Tree.Schedules.Add(new CallSystem(Schedule.Update, static _ => s_garbage = new byte[(s_garbage?.Length ?? 0) % 64 + 32]));
            Assert.Equal(ExitCode.ConditionFailed, host.Run());
            Assert.InRange((int)host.Frames, RunSession.AllocationWarmupFrames, 150);
            run.Collect();
        }

        Assert.Equal((int)ExitCode.ConditionFailed, run.End(0));
        Assert.StartsWith("Call", run.Report.Allocations.Scopes[0].Name); // the system

        options = options with { MaxFrames = 10 };
        run = RunSession.Begin(options, [])!;
        using (var host = new HeadlessHost(settings, options))
            Assert.Equal(ExitCode.Ok, host.Run());
        Assert.Equal((int)ExitCode.ConditionFailed, run.End(0)); // nothing was measured
    }

    [Fact]
    public void MfeRunBuildsTheGamesCommandLine()
    {
        var command = new CommandLine(["--scene", "a.mfscene", "--frames", "90", "--screenshot-at", "30", "--budget", "cpu=8"], MfeCli.Flags);
        var options = GameHostOptions.Parse(RunCommand.GameArguments(command, "/out", "60"));
        Assert.Equal(("a.mfscene", 90, 60, 1, 60f), (options.Scene, options.MaxFrames, options.FixedFps, options.Seed, options.TimeoutSeconds));
        Assert.Equal(RunConditions.Error | RunConditions.Check, options.FailOn);
        Assert.True(options.Hidden);
        Assert.Equal(Path.Combine("/out", "report.json"), options.ReportPath);

        var replay = GameHostOptions.Parse(RunCommand.GameArguments(new CommandLine(["--replay-input", "a.mfinput", "--headless", "--fail-on", "none"], MfeCli.Flags), "/out", "60"));
        Assert.Null(replay.Seed); // the replay's
        Assert.Equal(0, replay.FixedFps); // too
        Assert.True(replay.Headless);
        Assert.Equal(RunConditions.None, replay.FailOn);
    }

    [Fact]
    public void MfeRunHasItsOwnUsageCode()
    {
        // 2 is a --fail-on condition here, not mfe's usual usage error.
        using var folder = new TemporaryProject();
        Assert.Equal(64, MfeCli.Run(["run", "--project", folder.Path, "--frames", "0"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(64, MfeCli.Run(["run", "--project", folder.Path, "--bogus", "1"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, MfeCli.Run(["run", "help"], TextWriter.Null, TextWriter.Null));
    }

    private static byte[]? s_garbage;

    private sealed class TreeScope : IDisposable
    {
        public SceneTree Tree { get; } = new();

        public void Dispose() => Tree.Shutdown();
    }

    private sealed class TemporaryProject : IDisposable
    {
        public TemporaryProject()
        {
            File.WriteAllText(System.IO.Path.Combine(Path, "project.mfproj"), """{"format": 1, "name": "T"}""");
            File.WriteAllText(System.IO.Path.Combine(Path, "T.Desktop.csproj"), "<Project />");
        }

        public string Path { get; } = Directory.CreateTempSubdirectory("mf-mfe-run-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
