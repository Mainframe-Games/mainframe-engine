using System.Text.Json;
using System.Xml.Linq;
using MainframeEngine.Cli;
using MainframeEngine.Testing;

namespace MainframeEngine.Tests.Runs;

/// <summary><c>mfe test</c> (docs/tools/scenario-tests.md) without a game: the file, its command line, and what passes.</summary>
public sealed class ScenarioTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mf-scenarios-").FullName;

    private string Folder => Path.Combine(_root, "run");

    public ScenarioTests()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(_root, "project.mfproj"), """{"format": 1, "name": "T"}""");
        File.WriteAllText(Path.Combine(_root, "T.Desktop.csproj"), "<Project />");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private Scenario Write(string name, string json)
    {
        var path = Path.Combine(_root, "Tests", "Scenarios", name + FileExtensions.Scenario);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return Scenario.Load(path);
    }

    private string Picture(string name, byte red)
    {
        var path = Path.Combine(Folder, name);
        var pixels = new byte[16 * 16 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 3]) = (red, 255);
        Png.WriteRgba8(path, 16, 16, pixels);
        return path;
    }

    private RunReportFile Report(byte red = 100) => new()
    {
        Device = new RunDevice { Name = "Test GPU", Driver = "lavapipe" },
        Screenshots = [new RunScreenshot { Frame = 60, Path = Picture("frame-000060.png", red) }],
        Counters = { ["Draw calls"] = new RunCounter { Last = 3, Max = 12 } },
        Checks = [new RunCheck { Name = "held", Passed = true, Frame = 5 }],
    };

    [Fact]
    public void AScenarioBecomesTheGamesCommandLine()
    {
        var scenario = Write("menu", """
            {
              // comments are fine
              "format": 1, "scene": "Assets/Scenes/a.mfscene", "frames": 90, "screenshots": [30, 90], "failOn": ["error"],
              "budget": { "cpu": 8.5 }, "arguments": ["--settings"]
            }
            """);
        Assert.Equal("menu", scenario.Name);
        var arguments = TestCommand.Arguments(scenario, Folder, "60");
        Assert.Equal([GameHostOptions.UserArgsSeparator, "--settings"], arguments[^2..]);
        var options = GameHostOptions.Parse(arguments);
        Assert.Equal(("Assets/Scenes/a.mfscene", 90, 60, 1), (options.Scene, options.MaxFrames, options.FixedFps, options.Seed));
        Assert.Equal(RunConditions.Error | RunConditions.Budget, options.FailOn);
        Assert.Contains("30,90", arguments);

        // A replay's own seed and rate stay, and its path is the scenario's.
        var replay = Write("replay", """{ "format": 1, "replayInput": "walk.mfinput", "headless": true }""");
        options = GameHostOptions.Parse(TestCommand.Arguments(replay, Folder, "60"));
        Assert.Equal((null, 0, true), (options.Seed, options.FixedFps, options.Headless));
        Assert.Contains(Path.Combine(_root, "Tests", "Scenarios", "walk.mfinput"), TestCommand.Arguments(replay, Folder, "60"));
    }

    [Theory]
    [InlineData("""{ "format": 2 }""", "format 2")]
    [InlineData("""{ "format": 1, "frame": 60 }""", "frame")] // a typo is not ignored
    [InlineData("""{ "format": 1, "frames": 0 }""", "frames")]
    [InlineData("""{ "format": 1, "frames": 60, "screenshots": [61] }""", "screenshots")]
    [InlineData("""{ "format": 1, "headless": true, "screenshots": [1] }""", "headless")]
    [InlineData("""{ "format": 1, "budget": { "ram": 1 } }""", "ram")]
    [InlineData("""{ "format": 1, "tolerance": { "percent": 100 } }""", "tolerance")]
    public void AWrongFileNamesItselfAndTheProblem(string json, string problem)
    {
        var e = Assert.Throws<InvalidDataException>(() => Write("wrong", json));
        Assert.Contains("wrong.mfscenario.json", e.Message, StringComparison.Ordinal);
        Assert.Contains(problem, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ScenariosAreChosenByNameAndErrorsComeBeforeTheBuild()
    {
        foreach (var name in (string[])["physics_2d", "physics_3d", "ui"])
            Write(name, """{ "format": 1 }""");
        Assert.Equal(["physics_2d", "physics_3d", "ui"], TestCommand.Select(_root, []).Select(static s => s.Name));
        Assert.Equal(["physics_2d", "physics_3d"], TestCommand.Select(_root, ["physics_*"]).Select(static s => s.Name));

        using var error = new StringWriter();
        Assert.Equal(2, MfeCli.Run(["test", "nope", "--project", _root], TextWriter.Null, error));
        Assert.Contains("physics_2d, physics_3d, ui", error.ToString(), StringComparison.Ordinal);
        Write("ui", """{ "format": 1, "failOn": ["sadness"] }""");
        Assert.Equal(2, MfeCli.Run(["test", "ui", "--project", _root], TextWriter.Null, error));
        Assert.Contains("sadness", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, MfeCli.Run(["test", "--update", "--require-goldens", "--project", _root], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void AnExitCodeACounterOrACheckFailsAScenario()
    {
        var scenario = Write("s", """{ "format": 1, "checks": ["held", "never"], "counters": { "Draw calls": 11, "Bananas": 1 } }""");
        var report = Report();
        report.Exit = new RunExit { Code = 2, Reason = "failOn", Condition = "error", Detail = "No path.", Frame = 7, File = "Enemy.cs", Line = 88 };
        var result = ScenarioJudge.Judge(scenario, report, Folder, GoldenMode.Compare);
        Assert.Collection(result.Failures,
            f => Assert.Equal("The run ended with failOn error (exit code 2) in frame 7: No path. (Enemy.cs:88)", f),
            f => Assert.Contains("'never'", f, StringComparison.Ordinal),
            f => Assert.Equal("Draw calls: 12, over the limit of 11.", f),
            f => Assert.Contains("It has: Draw calls", f, StringComparison.Ordinal));

        scenario = Write("s", """{ "format": 1, "checks": ["held"], "counters": { "Draw calls": 12 } }""");
        Assert.True(ScenarioJudge.Judge(scenario, Report(), Folder, GoldenMode.Compare).Passed);
    }

    [Fact]
    public void PicturesAreHeldAgainstTheGoldensOfTheirDriver()
    {
        var scenario = Write("s", """{ "format": 1, "screenshots": [60] }""");
        ScenarioResult Judge(byte red, GoldenMode mode) => ScenarioJudge.Judge(scenario, Report(red), Folder, mode);

        var none = Judge(100, GoldenMode.Compare);
        Assert.True(none.Passed);
        Assert.Equal("noGolden", none.Pictures[0].Status);
        Assert.Contains("--update", Assert.Single(none.Notes), StringComparison.Ordinal);
        Assert.False(Judge(100, GoldenMode.Require).Passed);

        var golden = Path.Combine(_root, "Tests", "Scenarios", "Goldens", "lavapipe", "s", "frame-000060.png");
        Assert.Equal("recorded", Judge(100, GoldenMode.Update).Pictures[0].Status);
        Assert.True(File.Exists(golden));
        File.Copy(golden, Path.Combine(Path.GetDirectoryName(golden)!, "frame-000010.png")); // of a frame the scenario no longer has
        Assert.Equal("same", Judge(103, GoldenMode.Require).Pictures[0].Status); // rounding

        var different = Judge(120, GoldenMode.Compare);
        Assert.Equal("different", different.Pictures[0].Status);
        Assert.Contains("100%", Assert.Single(different.Failures), StringComparison.Ordinal);
        Assert.True(File.Exists(different.Pictures[0].Diff));

        // A run that failed records nothing.
        var broken = Report(120);
        broken.Exit = new RunExit { Code = 2, Reason = "failOn" };
        var before = File.ReadAllBytes(golden);
        Assert.False(ScenarioJudge.Judge(scenario, broken, Folder, GoldenMode.Update).Passed);
        Assert.Equal(before, File.ReadAllBytes(golden));

        Assert.True(Judge(120, GoldenMode.Update).Passed);
        Assert.Equal(["frame-000060.png"], Directory.GetFiles(Path.GetDirectoryName(golden)!).Select(Path.GetFileName));
        Assert.True(Judge(120, GoldenMode.Require).Passed);
    }

    [Fact]
    public void ResultsAreJsonAndJUnit()
    {
        var results = new ScenarioResults
        {
            Seconds = 1.5,
            Scenarios = [new ScenarioResult { Name = "a", Seconds = 0.5, Notes = ["look"] }, new ScenarioResult { Name = "b", Seconds = 1, Failures = ["one <\u0001>", "two"] }],
        };
        var json = JsonElement.Parse(results.ToJson());
        Assert.Equal([true, false], json.GetProperty("scenarios").EnumerateArray().Select(static s => s.GetProperty("passed").GetBoolean()));

        var path = Path.Combine(Folder, "junit.xml");
        results.WriteJUnit(path);
        var suite = XDocument.Load(path).Root!;
        Assert.Equal(("2", "1", "1.5"), ((string?)suite.Attribute("tests"), (string?)suite.Attribute("failures"), (string?)suite.Attribute("time")));
        Assert.Equal("one <?>", (string?)suite.Elements("testcase").Last().Element("failure")!.Attribute("message"));
    }
}
