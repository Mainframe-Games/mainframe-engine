using MainframeEngine.Cli;
using MainframeEngine.Testing;

namespace MainframeEngine.Tests.Runs;

/// <summary><c>mfe perf</c> (docs/tools/perf-runs.md) without a game: what counts as slower.</summary>
public sealed class PerfTests
{
    private static readonly Scenario City = new() { Name = "city", Frames = 600 };

    private static RunReportFile Run(double cpu, double gpu) => new()
    {
        Device = new RunDevice { Name = "Test GPU" },
        Timings = new RunTimings { Cpu = new RunPercentiles { P50 = cpu, P95 = cpu * 1.5 }, Gpu = new RunPercentiles { P50 = gpu, P95 = gpu * 1.5 } },
    };

    private static PerfResult Judge(PerfBaseline baseline, params RunReportFile[] runs) => PerfJudge.Judge(City, runs, baseline, "Release", 10);

    private static PerfBaseline Recorded(params RunReportFile[] runs)
    {
        var baseline = new PerfBaseline();
        PerfJudge.Record(baseline, Judge(baseline, runs), "Release", "abc");
        return baseline;
    }

    [Fact]
    public void TheMedianOfTheRunsIsComparedWithTheBaseline()
    {
        var baseline = Recorded(Run(4, 8), Run(4.1, 8), Run(9, 8)); // one that was disturbed
        Assert.Equal(4.1, baseline.Devices["Test GPU"].Scenarios["city"].Milliseconds["cpu p50"]);

        Assert.Equal("same", Judge(baseline, Run(4.4, 8), Run(4.4, 8), Run(20, 8)).Verdict);
        var slower = Judge(baseline, Run(3, 9)); // the CPU got faster, which does not make up for the GPU
        Assert.Equal(("slower", "abc"), (slower.Verdict, slower.BaselineCommit));
        Assert.Equal([("cpu p50", "faster"), ("cpu p95", "faster"), ("gpu p50", "slower"), ("gpu p95", "slower")], slower.Metrics.Select(static m => (m.Name, m.Verdict!)));
        Assert.Equal(12.5, slower.Metrics[2].ChangePercent);
        Assert.Equal("faster", Judge(baseline, Run(3, 8)).Verdict);
    }

    [Fact]
    public void AFewHundredthsOfAMillisecondAreNoise() => Assert.Equal("same", Judge(Recorded(Run(0.1, 0.1)), Run(0.13, 0.13)).Verdict);

    [Fact]
    public void WhatCannotBeComparedSaysWhy()
    {
        var baseline = Recorded(Run(4, 8));
        var other = Run(9, 9);
        other.Device!.Name = "Another GPU";
        Assert.Equal("noBaseline", Judge(baseline, other).Verdict);
        Assert.Contains("600 frames", PerfJudge.Judge(City with { Frames = 60 }, [Run(9, 9)], baseline, "Release", 10).Detail, StringComparison.Ordinal);
        Assert.Contains("Release build", PerfJudge.Judge(City, [Run(9, 9)], baseline, "Debug", 10).Detail, StringComparison.Ordinal);

        var crashed = Run(1, 1);
        crashed.Exit = new RunExit { Code = 70, Reason = "crash", Detail = "Oh no." };
        var failed = Judge(baseline, Run(4, 8), crashed);
        Assert.Equal("failed", failed.Verdict);
        Assert.Contains("Oh no.", failed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBaselineKeepsWhatOtherMachinesRecorded()
    {
        var path = Path.GetTempFileName();
        try
        {
            var baseline = Recorded(Run(4, 8));
            var other = Run(9, 9);
            other.Device!.Name = "Another GPU";
            PerfJudge.Record(baseline, Judge(baseline, other), "Release", null);
            baseline.Save(path);
            var read = PerfBaseline.Load(path);
            Assert.Equal(["Another GPU", "Test GPU"], read.Devices.Keys);
            Assert.Equal("same", Judge(read, Run(4, 8)).Verdict);
            File.WriteAllText(path, "{ \"format\": 9 }");
            Assert.Throws<InvalidDataException>(() => PerfBaseline.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WithoutABaselineAScenarioHasToBeNamed()
    {
        var root = Directory.CreateTempSubdirectory("mf-perf-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "project.mfproj"), """{"format": 1, "name": "T"}""");
            File.WriteAllText(Path.Combine(root, "T.Desktop.csproj"), "<Project />");
            Directory.CreateDirectory(Path.Combine(root, Scenario.Folder));
            File.WriteAllText(Path.Combine(root, Scenario.Folder, "a.mfscenario.json"), """{ "format": 1 }""");
            using var error = new StringWriter();
            Assert.Equal(2, MfeCli.Run(["perf", "--project", root], TextWriter.Null, error));
            Assert.Contains("name the ones to time", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(2, MfeCli.Run(["perf", "a", "--runs", "0", "--project", root], TextWriter.Null, TextWriter.Null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
