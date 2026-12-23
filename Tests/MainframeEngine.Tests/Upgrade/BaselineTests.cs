using System.Numerics;
using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Upgrade;

/// <summary><c>--watch-out</c> and <c>mfe upgrade baseline</c> (issue #430, docs/upgrade/2.0/sameness.md).</summary>
[Collection(nameof(SerialResources))]
public sealed class BaselineTests : IDisposable
{
    private const string Header = """{"format":1,"scene":"Assets/Scenes/Main.mfscene","fixedFps":60,"seed":7,"device":"Test GPU"}""";

    private readonly string _root = Directory.CreateTempSubdirectory("mf-baseline").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name, params string[] lines)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, Baseline.WatchFile), lines);
        return folder;
    }

    private static string Tick(int tick, double x, int health = 3) => FormattableString.Invariant(
        $"{{\"tick\":{tick},\"values\":{{\"Player\":{{\"position\":[{x},2],\"Health\":{health}}},\"Enemy\":null}}}}");

    [Fact]
    public void TheSameRunMatches()
    {
        string[] lines = [Header, """{"tick":0,"event":"scene","name":"Main"}""", Tick(0, 1), Tick(1, 1.5)];
        var result = Baseline.Compare(Folder("a", lines), Folder("b", lines));

        Assert.Null(result.Failure);
        Assert.Equal(2, result.Ticks);
        Assert.Equal(1, result.Events);
    }

    [Fact]
    public void APositionWithinTheToleranceMatches()
    {
        var result = Baseline.Compare(Folder("a", Header, Tick(0, 1)), Folder("b", Header, Tick(0, 1 + BaselineTolerances.Position / 2)));

        Assert.Null(result.Failure);
    }

    [Fact]
    public void AWatchedValueThatDiffersFailsWithTheTickTheNodeAndBothValues()
    {
        var result = Baseline.Compare(Folder("a", Header, Tick(0, 1), Tick(1, 1.25)), Folder("b", Header, Tick(0, 1), Tick(1, 1.2731)));

        Assert.NotNull(result.Failure);
        Assert.Contains("FAIL tick 1  Player", result.Failure);
        Assert.Contains("position.x  1.25 -> 1.2731  (tolerance 0.0001)", result.Failure);
        Assert.Contains("1 ticks matched", result.Failure);
    }

    [Fact]
    public void AnIntegerIsComparedExactly()
    {
        var result = Baseline.Compare(Folder("a", Header, Tick(0, 1, health: 3)), Folder("b", Header, Tick(0, 1, health: 2)));

        Assert.Contains("Health  3 -> 2  (integers are exact)", result.Failure);
    }

    [Fact]
    public void ANodeThatAppearsEarlierFails()
    {
        var withEnemy = """{"tick":0,"values":{"Player":{"position":[1,2],"Health":3},"Enemy":{"position":[0,0]}}}""";
        var result = Baseline.Compare(Folder("a", Header, Tick(0, 1)), Folder("b", Header, withEnemy));

        Assert.Contains("FAIL tick 0  Enemy", result.Failure);
        Assert.Contains("was not in the scene, and now is", result.Failure);
    }

    [Fact]
    public void AShorterRunFails()
    {
        var result = Baseline.Compare(Folder("a", Header, Tick(0, 1), Tick(1, 1)), Folder("b", Header, Tick(0, 1)));

        Assert.Contains("the run ended here", result.Failure);
    }

    [Fact]
    public void AnEventAtAnotherTickFailsButASavesTickIsNotCompared()
    {
        var sound = Baseline.Compare(
            Folder("a", Header, """{"tick":5,"event":"sound","name":"coin.wav"}""", Tick(0, 1)),
            Folder("b", Header, """{"tick":6,"event":"sound","name":"coin.wav"}""", Tick(0, 1)));
        var save = Baseline.Compare(
            Folder("c", Header, """{"tick":5,"event":"save","name":"best"}""", Tick(0, 1)),
            Folder("d", Header, """{"tick":9,"event":"save","name":"best"}""", Tick(0, 1)));

        Assert.Contains("FAIL event 1", sound.Failure);
        Assert.Contains("sound 'coin.wav' at tick 5 -> sound 'coin.wav' at tick 6", sound.Failure);
        Assert.Null(save.Failure);
    }

    [Fact]
    public void PicturesAreComparedOnTheDeviceThatRecordedThem()
    {
        var expected = Folder("a", Header, Tick(0, 1));
        var same = Folder("b", Header, Tick(0, 1));
        var changed = Folder("c", Header, Tick(0, 1));
        var otherDevice = Folder("d", Header.Replace("Test GPU", "Other GPU"), Tick(0, 1));
        var grey = new byte[16 * 16 * 4];
        Array.Fill(grey, (byte)128);
        var white = new byte[grey.Length];
        Array.Fill(white, (byte)255);
        Png.WriteRgba8(Path.Combine(expected, "frame-000010.png"), 16, 16, grey);
        Png.WriteRgba8(Path.Combine(same, "frame-000010.png"), 16, 16, grey);
        Png.WriteRgba8(Path.Combine(changed, "frame-000010.png"), 16, 16, white);
        Png.WriteRgba8(Path.Combine(otherDevice, "frame-000010.png"), 16, 16, white);

        Assert.Equal(1, Baseline.Compare(expected, same).Pictures);
        Assert.Contains("FAIL frame-000010.png", Baseline.Compare(expected, changed).Failure);
        var skipped = Baseline.Compare(expected, otherDevice);
        Assert.Null(skipped.Failure);
        Assert.Contains("pictures not compared", skipped.PicturesSkipped);
    }

    [Fact]
    public void AReplayRunsItsHeaderAndASceneWithoutOneRunsSeededWithNoInput()
    {
        var replayed = BaselineCommand.GameArguments("Assets/Scenes/Main.mfscene", "/p/upgrade/replays/main.mfinput", 400, seed: 1, "/out", "/p/upgrade/watch.json");
        var plain = BaselineCommand.GameArguments("Assets/Scenes/Menu.mfscene", replay: null, 300, seed: 5, "/out", watch: null);

        Assert.Equal(["--replay-input", "/p/upgrade/replays/main.mfinput"], replayed[^2..]);
        Assert.Contains("--watch", replayed);
        Assert.DoesNotContain("--seed", replayed);
        Assert.Equal(["--scene", "Assets/Scenes/Menu.mfscene", "--seed", "5", "--fixed-fps", "60", "--sync-load"], plain[^7..]);
        Assert.Equal("60,120,180,240", plain[plain.IndexOf("--screenshot-at") + 1]);
        Assert.DoesNotContain("--watch", plain);
    }

    [Fact]
    public void CheckingWithoutABaselineSaysHowToRecordOne()
    {
        File.WriteAllText(Path.Combine(_root, ProjectSettings.FileName), """{ "format": 8, "name": "T", "mainScene": "Assets/Scenes/Main.mfscene" }""");
        var error = new StringWriter();

        var code = MfeCli.Run(["upgrade", "baseline", "--check", "--project", _root], new StringWriter(), error);

        Assert.Equal(2, code);
        Assert.Contains("upgrade/baseline/main has no baseline; record it with 'mfe upgrade baseline'.", error.ToString());
    }

    [Fact]
    public void TheWatchRunWritesTheListedValuesPerUpdateAndSceneChanges()
    {
        var list = Path.Combine(_root, "watch.json");
        File.WriteAllText(list, """{ "format": 1, "watch": [ { "node": "Mover", "values": ["position", "rotation", "Scale", "Nope"] }, { "node": "Clock", "values": ["OneShot", "WaitTime"] }, { "node": "Later", "values": ["position"] } ] }""");
        var output = Path.Combine(_root, "out", "watch.jsonl");
        var tree = new SceneTree(new ServerRegistry());
        var scene = new Node2D { Name = "Main" };
        var mover = new Node2D { Name = "Mover", Position = new Vector2(3, 4) };
        scene.AddChild(mover);
        scene.AddChild(new MainframeEngine.Timer { Name = "Clock", OneShot = true, WaitTime = 2.5f });
        tree.Root.AddChild(scene);
        tree.CurrentScene = scene;
        var options = GameHostOptions.Parse(["--watch-out", output, "--watch", list, "--fixed-fps", "60"]);

        using (var run = WatchRun.For(options, new ProjectSettings { Name = "T", MainScene = "Assets/Scenes/Main.mfscene" }, tree, "Test GPU")!)
        {
            run.Update();
            mover.Position = new Vector2(5, 4);
            run.Update();
        }

        scene.Free();
        var lines = File.ReadAllLines(output).Select(static line => JsonElement.Parse(line)).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal("Test GPU", lines[0].GetProperty("device").GetString());
        Assert.Equal(60, lines[0].GetProperty("fixedFps").GetInt32());
        Assert.Equal("scene", lines[1].GetProperty("event").GetString());
        var first = lines[2].GetProperty("values");
        Assert.Equal(3f, first.GetProperty("Mover").GetProperty("position")[0].GetSingle());
        Assert.Equal(0f, first.GetProperty("Mover").GetProperty("rotation").GetSingle());
        Assert.Equal(1f, first.GetProperty("Mover").GetProperty("Scale")[1].GetSingle());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("Mover").GetProperty("Nope").ValueKind);
        Assert.True(first.GetProperty("Clock").GetProperty("OneShot").GetBoolean());
        Assert.Equal(2.5f, first.GetProperty("Clock").GetProperty("WaitTime").GetSingle());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("Later").ValueKind);
        Assert.Equal(5f, lines[3].GetProperty("values").GetProperty("Mover").GetProperty("position")[0].GetSingle());
    }

    [Fact]
    public void WatchNeedsWatchOut()
    {
        var e = Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--watch", "upgrade/watch.json"]));

        Assert.Contains("--watch-out", e.Message);
    }
}
