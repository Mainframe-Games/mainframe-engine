using System.Numerics;
using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Ecs;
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
            Folder("b", Header, """{"tick":7,"event":"sound","name":"coin.wav"}""", Tick(0, 1)));
        var early = Baseline.Compare(
            Folder("a", Header, """{"tick":5,"event":"sound","name":"coin.wav"}""", Tick(0, 1)),
            Folder("b", Header, """{"tick":4,"event":"sound","name":"coin.wav"}""", Tick(0, 1)));
        var save = Baseline.Compare(
            Folder("c", Header, """{"tick":5,"event":"save","name":"best"}""", Tick(0, 1)),
            Folder("d", Header, """{"tick":9,"event":"save","name":"best"}""", Tick(0, 1)));

        Assert.Contains("FAIL event 1", sound.Failure);
        Assert.Contains("sound 'coin.wav' at tick 5 -> sound 'coin.wav' at tick 7", sound.Failure);
        Assert.Contains("FAIL event 1", early.Failure);
        Assert.Null(save.Failure);
    }

    [Fact]
    public void AnEventMayComeOneTickLaterBecauseASystemReadsItAfterTheStep()
    {
        var result = Baseline.Compare(
            Folder("a", Header, """{"tick":5,"event":"sound","name":"coin.wav"}""", Tick(0, 1)),
            Folder("b", Header, """{"tick":6,"event":"sound","name":"coin.wav"}""", Tick(0, 1)));

        Assert.Null(result.Failure);
        Assert.Equal(1, result.Events);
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
        Assert.DoesNotContain("--float-delta", plain);
        Assert.Contains("--float-delta", BaselineCommand.GameArguments("Assets/Scenes/Menu.mfscene", replay: null, 300, seed: 5, "/out", watch: null, from1x: true));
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
        File.WriteAllText(list, """{ "format": 1, "watch": [ { "node": "Mover", "values": ["position", "rotation", "OneShot", "WaitTime", "Nope"] }, { "node": "Later", "values": ["position"] } ] }""");
        var output = Path.Combine(_root, "out", "watch.jsonl");
        var tree = new SceneTree(new ServerRegistry());
        using (var world = new World())
            tree.ChangeScene(EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["Mover"] = world.Spawn(new LocalTransform(new Vector3(3, 4, 0)), default(GlobalTransform), new Countdown(2.5f, oneShot: true)) }));
        var mover = tree.World.Resource<SceneEntities>()["Mover"];
        var options = GameHostOptions.Parse(["--watch-out", output, "--watch", list, "--fixed-fps", "60"]);

        using (var run = WatchRun.For(options, new ProjectSettings { Name = "T", MainScene = "Assets/Scenes/Main.mfscene" }, tree, "Test GPU")!)
        {
            run.Update();
            tree.World.Get<LocalTransform>(mover).Translation = new Vector3(5, 4, 0);
            tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
            run.Update();
        }

        tree.Shutdown();
        var lines = File.ReadAllLines(output).Select(static line => JsonElement.Parse(line)).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal("Test GPU", lines[0].GetProperty("device").GetString());
        Assert.Equal(60, lines[0].GetProperty("fixedFps").GetInt32());
        Assert.Equal("scene", lines[1].GetProperty("event").GetString());
        var first = lines[2].GetProperty("values");
        Assert.Equal(3f, first.GetProperty("Mover").GetProperty("position")[0].GetSingle());
        Assert.Equal(1f, first.GetProperty("Mover").GetProperty("rotation")[3].GetSingle());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("Mover").GetProperty("Nope").ValueKind);
        Assert.True(first.GetProperty("Mover").GetProperty("OneShot").GetBoolean());
        Assert.Equal(2.5f, first.GetProperty("Mover").GetProperty("WaitTime").GetSingle());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("Later").ValueKind);
        Assert.Equal(5f, lines[3].GetProperty("values").GetProperty("Mover").GetProperty("position")[0].GetSingle());
    }

    [Fact]
    public void TheWatchRunFindsTheEntitiesThatStandForTheNodes()
    {
        var values = WatchEntities("""
            { "watch": [
              { "node": "Arena/Mover", "values": ["position", "rotation", "WaitTime", "Left=Countdown.WaitTime", "Nope"] },
              { "node": "Enemy1", "entity": "DrawOrder.Z=7", "values": ["position", "Z"] },
              { "node": "Box", "entity": "box3d", "values": ["position", "rotation"] },
              { "node": "Later", "entity": "DrawOrder.Z=8", "values": ["position"] } ] }
            """);

        var mover = values.GetProperty("Arena/Mover");
        Assert.Equal([3f, 4f], mover.GetProperty("position").EnumerateArray().Select(static n => n.GetSingle()));
        Assert.Equal(0.5f, mover.GetProperty("rotation").GetSingle(), 1e-5f);
        Assert.Equal(1f, mover.GetProperty("WaitTime").GetSingle()); // the value of a new one is written too
        Assert.Equal(1f, mover.GetProperty("Left").GetSingle());
        Assert.Equal(JsonValueKind.Null, mover.GetProperty("Nope").ValueKind);
        Assert.Equal([13f, 4f], values.GetProperty("Enemy1").GetProperty("position").EnumerateArray().Select(static n => MathF.Round(n.GetSingle())));
        Assert.Equal(7, values.GetProperty("Enemy1").GetProperty("Z").GetInt32());
        Assert.Equal([64f, 1f, 0f], values.GetProperty("Box").GetProperty("position").EnumerateArray().Select(static n => n.GetSingle())); // the cell counts
        Assert.Equal(4, values.GetProperty("Box").GetProperty("rotation").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, values.GetProperty("Later").ValueKind);
    }

    [Fact]
    public void WithoutAListTheWatchRunWritesTheEntitiesThatMove()
    {
        var values = WatchEntities(null);

        Assert.Equal("box3d", Assert.Single(values.EnumerateObject()).Name);
    }

    // The values of one update of a scene with a wall, a box and two things on the canvas.
    private JsonElement WatchEntities(string? list)
    {
        using var world = new World();
        var mover = world.Spawn(new LocalTransform2D(new Vector2(3, 4), 0.5f), new Countdown(1f));
        var child = world.Spawn(new LocalTransform2D(Vector2.Transform(new Vector2(10, 0), Matrix3x2.CreateRotation(-0.5f))), new Parent(mover), new DrawOrder(7));
        var scene = EntityScene.FromWorld(world, new Dictionary<string, Entity>
        {
            ["Mover"] = mover,
            ["child"] = child,
            ["wall"] = world.Spawn(LocalTransform.Identity, new Body3D(BodyMode.Static)),
            ["box3d"] = world.Spawn(new LocalTransform(Vector3.UnitY), new WorldCell(1, 0, 0), new Body3D(BodyMode.Kinematic)),
        });
        var tree = new SceneTree(new ServerRegistry());
        tree.ChangeScene(scene);
        tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
        var output = Path.Combine(_root, "watch.jsonl");
        string[] arguments = ["--watch-out", output];
        if (list is not null)
        {
            var file = Path.Combine(_root, "watch.json");
            File.WriteAllText(file, list);
            arguments = [.. arguments, "--watch", file];
        }

        using (var run = WatchRun.For(GameHostOptions.Parse(arguments), new ProjectSettings { Name = "T" }, tree, "Test GPU")!)
            run.Update();
        tree.Shutdown();
        return JsonElement.Parse(File.ReadLines(output).Last()).GetProperty("values");
    }

    [Fact]
    public void WatchNeedsWatchOut()
    {
        var e = Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--watch", "upgrade/watch.json"]));

        Assert.Contains("--watch-out", e.Message);
    }
}
