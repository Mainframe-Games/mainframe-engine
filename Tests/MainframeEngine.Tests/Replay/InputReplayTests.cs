using System.Numerics;
using System.Text;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Replay;

/// <summary>Tests that seed <see cref="GameRandom"/> or count its draws run alone: other tests draw from it too (particles).</summary>
[CollectionDefinition(nameof(SerialGameRandom), DisableParallelization = true)]
public sealed class SerialGameRandom;

/// <summary>What a replay must repeat: every input event and, each fixed tick, the action state and a random draw.</summary>
internal sealed class ReplayWatch : IInputServer
{
    public List<string> Log { get; } = [];
    public bool Quiet { get; set; }
    public int Events { get; private set; }

    public bool HandleInput(InputEvent inputEvent)
    {
        Events++;
        if (Quiet)
            return false;
        Log.Add(inputEvent switch
        {
            InputEventKey e => $"key {e.Key} {e.Scancode} {e.Pressed}",
            InputEventText e => $"text {e.Character}",
            InputEventMouseButton e => $"button {e.Button} {e.Pressed} {Bits(e.Position)}",
            InputEventMouseMotion e => $"motion {Bits(e.Position)} {Bits(e.Relative)}",
            InputEventMouseWheel e => $"wheel {Bits(e.Delta)}",
            InputEventGamepadButton e => $"pad {e.Device} {e.Button} {e.Pressed}",
            InputEventGamepadAxis e => $"axis {e.Device} {e.Axis} {Bits(e.Value)}",
            InputEventAction e => $"action {e.Action} {e.Pressed} {e.Strength}",
            _ => inputEvent.ToString() ?? "",
        });
        return false;
    }

    public void Step(SceneTree tree)
    {
        if (!Quiet)
            Log.Add($"tick {tree.Input.InputTick} jump={tree.Input.IsActionPressed("jump")} move={tree.Input.GetActionStrength("move")} random={GameRandom.Next()}");
    }

    public void Dispose()
    {
    }

    // Exact floats: a replay that rounds a position is not the same run.
    private static string Bits(Vector2 v) => $"{BitConverter.SingleToInt32Bits(v.X):x8}/{BitConverter.SingleToInt32Bits(v.Y):x8}";
}

[Collection(nameof(SerialGameRandom))]
public sealed class InputReplayTests
{
    private const string Header = """{"format":1,"project":"Test","scene":"","fixedFps":60,"seed":7,"engine":"0.0.0"}""";

    private static ProjectSettings Settings()
    {
        var settings = new ProjectSettings { Name = "ReplayTest" };
        settings.Audio.Enabled = false;
        settings.Input.AddAction("jump");
        settings.Input.Bind("jump", InputBinding.Key(Key.Space));
        settings.Input.AddAction("move");
        return settings;
    }

    private static HeadlessHost Host(GameHostOptions options, out ReplayWatch watch)
    {
        var settings = Settings();
        var host = new HeadlessHost(settings, options);
        host.Tree.Input.Map = settings.Input; // the session applies it at its first update; the tests push before that
        var watching = watch = new ReplayWatch();
        host.Tree.Servers.Register(watching);
        host.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, _ => watching.Step(host.Tree)));
        return host;
    }

    private static string TempFile(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mf-replay-{Guid.NewGuid():N}{FileExtensions.InputReplay}");
        File.WriteAllText(path, text);
        return path;
    }

    private static InputEvent[] DeviceEvents() =>
    [
        new InputEventKey { Key = Key.Space, Scancode = 44, Pressed = true },
        new InputEventText { Character = 'é' },
        new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = new Vector2(0.1f, 719.333f) },
        new InputEventMouseMotion { Position = new Vector2(1f / 3f, 2.5e-7f), Relative = new Vector2(-0.7f, 123456.79f) },
        new InputEventMouseWheel { Delta = new Vector2(0f, -1.25f) },
        new InputEventGamepadButton { Device = 1, Button = ButtonName.A, Pressed = true },
        new InputEventGamepadAxis { Device = 1, Axis = GamepadAxis.LeftStick, Value = new Vector2(0.123456789f, -1f) },
        new InputEventKey { Key = Key.Space, Scancode = 44, Pressed = false },
    ];

    private static string Record(InputEvent[] events, int ticks)
    {
        var stream = new MemoryStream();
        using (var recorder = new InputRecorder(stream, new InputReplayHeader { Project = "Test", Seed = 7 }))
        {
            for (var tick = 0; tick < ticks; tick++)
            {
                recorder.Tick = tick;
                foreach (var e in events)
                    recorder.Record(e);
            }

            recorder.Flush();
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    [Fact]
    public void ARecordingReplaysEveryDeviceEventExactly()
    {
        var events = DeviceEvents();
        var text = Record(events, 2);
        var replay = InputReplay.Parse(text);

        Assert.Equal(7, replay.Header.Seed);
        Assert.Equal(events.Length * 2, replay.Count);
        Assert.Equal(1, replay.LastTick);

        using var recorded = Host(new GameHostOptions(), out var direct);
        foreach (var e in events)
            recorded.Tree.PushInput(e);
        using var replayed = Host(new GameHostOptions(), out var fromFile);
        replay.Advance(replayed.Tree, 0);

        Assert.Equal(direct.Log, fromFile.Log);
        Assert.False(replay.IsFinished);
        replay.Advance(replayed.Tree, 1);
        Assert.True(replay.IsFinished);
    }

    [Fact]
    public void EventsBeforeTheStartSceneAreNotRecorded()
    {
        var stream = new MemoryStream();
        using var recorder = new InputRecorder(stream, new InputReplayHeader());
        recorder.Record(new InputEventKey { Key = Key.A, Pressed = true }); // Tick is -1 until the input clock starts
        Assert.Equal(0, recorder.Count);
    }

    [Fact]
    public void HandWrittenActionLinesPressHoldAndSetStrength()
    {
        var replay = InputReplay.Parse(Header + """

            {"tick":2,"action":"jump","hold":3}
            {"tick":1,"action":"move","strength":0.5}
            {"tick":4,"action":"move","strength":0}
            {"tick":4,"hash":"00ff"}
            {"tick":5,"later":"1"}
            {"tick":6,"action":"jump","pressed":true}
            """);
        Assert.Equal(5, replay.Count); // the hold is a press and a release; the line of a later engine is skipped
        Assert.Equal(0xffUL, replay.Hashes[4]);

        using var host = Host(new GameHostOptions(), out var watch);
        var input = host.Tree.Input;
        replay.Advance(host.Tree, 1);
        Assert.Equal(0.5f, input.GetActionStrength("move"));
        Assert.False(input.IsActionPressed("jump"));
        replay.Advance(host.Tree, 2);
        Assert.True(input.IsActionPressed("jump"));
        replay.Advance(host.Tree, 4);
        Assert.True(input.IsActionPressed("jump"));
        Assert.Equal(0f, input.GetActionStrength("move"));
        replay.Advance(host.Tree, 5);
        Assert.False(input.IsActionPressed("jump"));
        replay.Advance(host.Tree, 6);
        Assert.True(input.IsActionPressed("jump"));
        Assert.Equal(5, watch.Events);
    }

    [Theory]
    [InlineData("", "The file is empty.")]
    [InlineData("""{"project":"x"}""", "Line 1:")]
    [InlineData("""{"format":99}""", "Line 1:")]
    [InlineData(Header + "\n{\"action\":\"jump\"}", "Line 2:")]
    [InlineData(Header + "\n\n{\"tick\":1,\"key\":\"NoSuchKey\",\"pressed\":true}", "Line 3:")]
    [InlineData(Header + "\n{\"tick\":1,\"hash\":\"no\"}", "Line 2:")]
    [InlineData(Header + "\n{\"tick\":1,", "Line 2:")]
    public void ABadFileNamesItsLine(string text, string expected)
    {
        var error = Assert.Throws<InvalidDataException>(() => InputReplay.Parse(text));
        Assert.StartsWith(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RecordingAllocatesNothingPerEvent()
    {
        var events = DeviceEvents();
        using var recorder = new InputRecorder(new MemoryStream(4 << 20), new InputReplayHeader());
        recorder.Tick = 0;
        foreach (var e in events)
            recorder.Record(e); // warm-up: the enum name tables

        var allocated = AllocationGate.SmallestWindow(() =>
        {
            for (var tick = 1; tick <= 500; tick++)
            {
                recorder.Tick = tick;
                foreach (var e in events)
                    recorder.Record(e);
            }
        });

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void ReplayingAllocatesNothingPerEvent()
    {
        var text = new StringBuilder(Record(DeviceEvents(), 200));
        for (var tick = 0; tick < 200; tick++)
            text.Append("{\"tick\":").Append(tick).Append(",\"action\":\"move\",\"strength\":0.25}\n");
        var replay = InputReplay.Parse(text.ToString());
        using var host = Host(new GameHostOptions(), out var watch);
        watch.Quiet = true;
        for (var tick = 0; tick < 200; tick++)
            replay.Advance(host.Tree, tick); // warm-up

        var allocated = AllocationGate.SmallestWindow(() =>
        {
            replay.Rewind();
            for (var tick = 0; tick < 200; tick++)
                replay.Advance(host.Tree, tick);
        });

        Assert.Equal(0, allocated);
        Assert.True(watch.Events >= replay.Count * 2);
    }

    [Fact]
    public void TheSameSeedGivesTheSameNumbers()
    {
        GameRandom.Seed = 1234;
        var first = (GameRandom.Next(), GameRandom.Next(10), GameRandom.Next(-5, 5), GameRandom.NextSingle(), GameRandom.NextDouble(), GameRandom.Range(2f, 3f));
        GameRandom.Seed = 1234;
        var second = (GameRandom.Next(), GameRandom.Next(10), GameRandom.Next(-5, 5), GameRandom.NextSingle(), GameRandom.NextDouble(), GameRandom.Range(2f, 3f));

        Assert.Equal(first, second);
        Assert.Equal(1234, GameRandom.Seed);
        Assert.InRange(first.Item6, 2f, 3f);
        GameRandom.Seed = 4321;
        Assert.NotEqual(first.Item1, GameRandom.Next());
    }

    [Fact]
    public void TheFlagsParse()
    {
        var options = GameHostOptions.Parse(["--seed", "-42", "--record-input", "run.mfinput", "--screenshot-at", "120, 60,120", "--screenshot-dir", "shots"]);
        Assert.Equal(-42, options.Seed);
        Assert.Equal("run.mfinput", options.RecordInputPath);
        Assert.Equal([60, 120], options.ScreenshotAt);
        Assert.Equal(Path.Combine("shots", "frame-000060.png"), options.ScreenshotAtPath(60));
        Assert.Equal("run.mfinput", GameHostOptions.Parse(["--replay-input", "run.mfinput"]).ReplayInputPath);
        Assert.Null(GameHostOptions.Parse([]).Seed);

        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--seed", "many"]));
        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--screenshot-at", "0"]));
        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--record-input", "a.mfinput", "--replay-input", "./a.mfinput"]));
        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--headless", "--screenshot-at", "10"]));
    }

    [Fact]
    public void AReplayTakesItsRunFromTheHeaderUnlessTheCommandLineSaysOtherwise()
    {
        var path = TempFile("""{"format":1,"project":"Test","scene":"Assets/Scenes/a.mfscene","fixedFps":30,"seed":7,"engine":"0.0.0"}""" + "\n");
        try
        {
            var options = GameHostOptions.Parse(["--replay-input", path]).WithInputReplay();
            Assert.Equal((30, 7, "Assets/Scenes/a.mfscene", true), (options.FixedFps, options.Seed, options.Scene, options.SyncLoad));

            var given = GameHostOptions.Parse(["--replay-input", path, "--seed", "9", "--fixed-fps", "120", "--scene", "b.mfscene"]).WithInputReplay();
            Assert.Equal((120, 9, "b.mfscene"), (given.FixedFps, given.Seed, given.Scene));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // One run: 40 fixed updates of the watch under the replay (or the recording) the options name.
    private static List<string> Run(GameHostOptions options, Action<HeadlessHost>? eachFrame = null)
    {
        using var host = Host(options with { MaxFrames = 40, FixedFps = 60 }, out var watch);
        if (eachFrame is null)
        {
            Assert.Equal(ExitCode.Ok, host.Run());
        }
        else
        {
            for (var frame = 0; frame < 40; frame++)
            {
                eachFrame(host);
                host.Step(1f / 60f);
            }
        }

        return watch.Log;
    }

    [Fact]
    public void TwoReplaysOfOneFileAndSeedAreIdenticalAtEveryTick()
    {
        var path = TempFile(Header + """

            {"tick":3,"key":"Space","scancode":44,"pressed":true}
            {"tick":3,"mouseMotion":[10.5,20.25],"relative":[1,0]}
            {"tick":9,"key":"Space","scancode":44,"pressed":false}
            {"tick":12,"action":"move","strength":0.75}
            {"tick":20,"action":"jump","hold":5}
            """);
        try
        {
            var options = GameHostOptions.Parse(["--replay-input", path]).WithInputReplay();
            var first = Run(options);
            var second = Run(options);

            Assert.Equal(first, second);
            Assert.Contains(first, static line => line.StartsWith("tick 2 jump=False move=0 ", StringComparison.Ordinal));
            Assert.Contains(first, static line => line.StartsWith("tick 3 jump=True ", StringComparison.Ordinal));
            Assert.Contains(first, static line => line.StartsWith("tick 9 jump=False ", StringComparison.Ordinal));
            Assert.Contains(first, static line => line.StartsWith("tick 12 jump=False move=0.75 ", StringComparison.Ordinal));
            Assert.Contains(first, static line => line.StartsWith("tick 24 jump=True ", StringComparison.Ordinal));
            Assert.Contains(first, static line => line.StartsWith("tick 25 jump=False ", StringComparison.Ordinal));
            Assert.Equal(40, first.Count(static line => line.StartsWith("tick ", StringComparison.Ordinal)));

            var otherSeed = Run(options with { Seed = 8 });
            Assert.NotEqual(first, otherSeed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ARecordedRunReplaysToTheSameValues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mf-record-{Guid.NewGuid():N}{FileExtensions.InputReplay}");
        try
        {
            // The devices of the recorded run: what InputRouter does with a Silk callback.
            var down = new InputEventKey { Key = Key.Space, Scancode = 44, Pressed = true };
            var up = new InputEventKey { Key = Key.Space, Scancode = 44, Pressed = false };
            var frame = 0;
            var recorded = Run(new GameHostOptions { Seed = 77, RecordInputPath = path }, host =>
            {
                if (frame is 5 or 11)
                {
                    var e = frame == 5 ? down : up;
                    var recorder = host.Tree.Input.DeviceRecorder!;
                    recorder.Tick = host.Tree.Input.InputTick;
                    recorder.Record(e);
                    host.Tree.PushInput(e);
                }

                frame++;
            });

            var header = InputReplayHeader.ReadFile(path);
            Assert.Equal((1, "ReplayTest", 60, 77), (header.Format, header.Project, header.FixedFps, header.Seed));

            var replayed = Run(GameHostOptions.Parse(["--replay-input", path]).WithInputReplay());
            Assert.Equal(recorded, replayed);
            Assert.Contains(recorded, static line => line.Contains("jump=True", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AReplayIgnoresTheDevices()
    {
        var path = TempFile(Header + "\n");
        try
        {
            using var host = Host(GameHostOptions.Parse(["--replay-input", path]).WithInputReplay(), out _);
            Assert.True(host.Tree.Input.DevicesIgnored);
            Assert.False(host.Tree.Input.SetWindowFocused(false)); // focus changes are a device too
        }
        finally
        {
            File.Delete(path);
        }
    }
}
