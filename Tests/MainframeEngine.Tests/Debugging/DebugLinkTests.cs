using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Profiling;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Debugging;

/// <summary>A client talks to a running game over <c>--debug-port</c> (issue #423).</summary>
[Collection(nameof(SerialProfiler))] // the run being watched and GameRandom are process-wide
public sealed class DebugLinkTests : IDisposable
{
    private struct Counting
    {
        public int Steps;
        public int Jumps;
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("mf-debug-").FullName;

    public void Dispose()
    {
        RunSession.Current?.Abandon();
        Directory.Delete(_folder, recursive: true);
    }

    private string File(string name) => Path.Combine(_folder, name);

    // The game runs here, until the client quits it; the client on a thread of its own.
    private RunReportFile Play(Action<DebugClient, World, Entity> client, params string[] args)
    {
        var settings = new ProjectSettings { Name = "DebugLinkTest" };
        settings.Audio.Enabled = false;
        settings.Window.MaxFps = 1000;
        settings.Input.AddAction("jump");
        var options = GameHostOptions.Parse(["--headless", "--debug-port", "0", "--fixed-fps", "60", "--timeout", "60", "--report", File("report.json"), .. args]).WithInputReplay();
        var run = RunSession.Begin(options, args)!;
        int exit;
        Task talk;
        using (var host = new HeadlessHost(settings, options))
        {
            var world = host.Tree.World;
            var entity = world.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new Counting());
            host.Tree.Schedules.Add(new Look());
            host.Tree.Schedules.Add(new Move());
            host.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, w =>
            {
                ref var it = ref w.Get<Counting>(entity);
                it.Steps++;
                if (host.Tree.Input.IsActionPressed("jump"))
                    it.Jumps++;
                w.Get<LocalTransform>(entity).Translation.X += GameRandom.NextSingle();
            }));
            talk = Task.Run(() =>
            {
                try
                {
                    using var connected = Connect();
                    client(connected, world, entity);
                }
                finally
                {
                    if (System.IO.File.Exists(File(DebugClient.FileName)))
                    {
                        using var last = Connect();
                        last.Call("run.quit", []);
                    }
                }
            });
            exit = (int)host.Run();
            run.Collect();
        }

        Assert.False(System.IO.File.Exists(File(DebugClient.FileName))); // nothing left to find
        exit = run.End(exit);
        Assert.True(exit == 0, run.Report.Exit.Detail); // before the client's failure, which may come of it
        talk.GetAwaiter().GetResult();
        return run.Report;
    }

    private DebugClient Connect()
    {
        var (port, token) = DebugClient.ReadFile(_folder)!.Value;
        return new DebugClient(port, token);
    }

    private static JsonElement Ask(DebugClient client, string method, params (string Name, object Value)[] parameters) =>
        client.Call(method, Array.ConvertAll(parameters, static p => (p.Name, p.Value is string text && text.StartsWith('[') ? JsonElement.Parse(text) : JsonSerializer.SerializeToElement(p.Value))));

    [Fact]
    public void AHeldGameStepsAsManyTicksAsAsked()
    {
        Play((client, world, entity) =>
        {
            var held = Ask(client, "run.pause");
            var tick = held.GetProperty("tick").GetInt64();
            Assert.True(held.GetProperty("held").GetBoolean());
            var steps = world.Read<Counting>(entity).Steps;
            Thread.Sleep(30);
            Assert.Equal(tick, Ask(client, "run.status").GetProperty("tick").GetInt64());

            Assert.Equal(tick + 25, Ask(client, "run.step", ("ticks", 25)).GetProperty("tick").GetInt64());
            Assert.Equal(steps + 25, world.Read<Counting>(entity).Steps);

            Assert.False(Ask(client, "run.resume").GetProperty("held").GetBoolean());
            while (Ask(client, "run.status").GetProperty("tick").GetInt64() == tick + 25)
                Thread.Sleep(1);
        });
    }

    [Fact]
    public void AFieldIsReadAndSetAsInASceneFile() => Play((client, world, entity) =>
    {
        Ask(client, "run.pause");
        var name = entity.ToString();
        var found = Ask(client, "inspect.find", ("component", "Counting"));
        Assert.Equal(1, found.GetProperty("found").GetInt32());
        Assert.Equal(name, found.GetProperty("entities")[0].GetProperty("entity").GetString());

        var set = Ask(client, "inspect.set", ("target", name), ("field", "LocalTransform.Translation"), ("value", "[4, 5, 6]"));
        Assert.Equal("[4,5,6]", set.GetProperty("components").GetProperty("LocalTransform").GetProperty("Translation").GetRawText());
        Assert.Equal(new Vector3(4, 5, 6), world.Read<LocalTransform>(entity).Translation);

        var all = Ask(client, "inspect.get", ("target", name));
        Assert.Equal("[4,5,6]", all.GetProperty("position").GetRawText());
        Assert.True(all.GetProperty("components").TryGetProperty("Counting", out _)); // no saved fields: as text
    });

    [Fact]
    public void EntitiesAndSystemsAreFoundByComponent() => Play((client, world, entity) =>
    {
        Ask(client, "run.pause");
        var found = Ask(client, "ecs.query", ("with", "Counting,LocalTransform"), ("without", "[\"Parent\"]"));
        Assert.Equal(1, found.GetProperty("found").GetInt32());
        var one = found.GetProperty("entities")[0];
        Assert.Equal(entity.ToString(), one.GetProperty("entity").GetString());
        Assert.Equal(["Counting", "LocalTransform"], one.GetProperty("components").EnumerateObject().Select(static c => c.Name));
        Assert.Equal(0, Ask(client, "ecs.query", ("with", "Counting"), ("without", "LocalTransform")).GetProperty("found").GetInt32());

        var kind = Ask(client, "ecs.archetypes").GetProperty("archetypes").EnumerateArray().Single(static a => a.GetProperty("components").EnumerateArray().Any(static c => c.GetString() == "Counting"));
        Assert.Equal(1, kind.GetProperty("entities").GetInt32());

        var all = Ask(client, "ecs.systems").EnumerateArray().Select(static s => s.GetProperty("name").GetString()!).ToArray();
        Assert.Contains("Debugged.Move", all);
        var writers = Ask(client, "ecs.systems", ("component", "Counting"), ("schedule", "update"));
        Assert.Equal(["Debugged.Move", "Debugged.Look"], writers.EnumerateArray().Select(static s => s.GetProperty("name").GetString()));
        Assert.Equal("Counting", writers[0].GetProperty("writes")[0].GetString());
        Assert.Equal(1, writers[0].GetProperty("entities").GetInt32());
        Assert.Equal("Debugged.Move", writers[1].GetProperty("after")[0].GetString());
    });

    private sealed class Move : EcsSystem
    {
        public override string Name => "Debugged.Move";
        public override Schedule Schedule => Schedule.Update;
        protected override void Describe(SystemAccess access) => access.Write<Counting>();
        protected override void Execute(ChunkView chunk)
        {
        }
    }

    private sealed class Look : EcsSystem
    {
        public override string Name => "Debugged.Look";
        public override Schedule Schedule => Schedule.Update;
        protected override void Describe(SystemAccess access) => access.Read<Counting>().Has<LocalTransform>().RunsAfter("Debugged.Move");
        protected override void Execute(ChunkView chunk)
        {
        }
    }

    [Fact]
    public void AMistakeSaysWhatWouldBeRight() => Play((client, _, entity) =>
    {
        var target = ("target", (object)entity.ToString());
        Assert.Contains("rpc.methods", Assert.Throws<InputException>(() => Ask(client, "run.stop")).Message, StringComparison.Ordinal);
        Assert.Contains("ticks", Assert.Throws<InputException>(() => Ask(client, "run.step", ("tick", 1))).Message, StringComparison.Ordinal);
        Assert.Contains("inspect.find", Assert.Throws<InputException>(() => Ask(client, "inspect.get", ("target", "Nobody"))).Message, StringComparison.Ordinal);
        Assert.Contains("Translation", Assert.Throws<InputException>(() => Ask(client, "inspect.set", target, ("field", "LocalTransform.Position"), ("value", 1))).Message, StringComparison.Ordinal);
        Assert.Contains("LocalTransform", Assert.Throws<InputException>(() => Ask(client, "inspect.set", target, ("field", "Body3D.Mode"), ("value", 1))).Message, StringComparison.Ordinal);
        Assert.Contains("cannot be read", Assert.Throws<InputException>(() => Ask(client, "inspect.set", target, ("field", "LocalTransform.Translation"), ("value", "up"))).Message, StringComparison.Ordinal);
        Assert.Contains("Counting", Assert.Throws<InputException>(() => Ask(client, "inspect.find", ("component", "Count"))).Message, StringComparison.Ordinal);
        Assert.Contains("jump", Assert.Throws<InputException>(() => Ask(client, "input.send", ("events", """[{"action": "jmup"}]"""))).Message, StringComparison.Ordinal);
        Assert.Contains("headless", Assert.Throws<InputException>(() => Ask(client, "capture.screenshot")).Message, StringComparison.Ordinal);
    });

    [Fact]
    public void SentInputIsPressedForItsTicks() => Play((client, world, entity) =>
    {
        Ask(client, "run.pause");
        var before = world.Read<Counting>(entity).Jumps;
        var sent = Ask(client, "input.send", ("events", """[{"action": "jump", "tick": 2, "hold": 3}]"""));
        Assert.Equal(2, sent.GetProperty("events").GetInt32());
        Ask(client, "run.step", ("ticks", 10));
        Assert.Equal(before + 3, world.Read<Counting>(entity).Jumps);
    });

    /// <summary>Holding and stepping leave no trace in the game: a replay that is held still matches its recording.</summary>
    [Fact]
    public void AHeldReplayIsTheSameRun()
    {
        System.IO.File.WriteAllText(File("script.mfinput"), """
            {"format":1,"project":"T","scene":"","fixedFps":60,"seed":7}
            {"tick":60,"action":"jump","hold":3}

            """);
        Play((client, _, _) =>
        {
            while (Ask(client, "run.status").GetProperty("tick").GetInt64() < 100)
                Thread.Sleep(1);
        }, "--replay-input", File("script.mfinput"), "--record-input", File("recorded.mfinput"));

        var report = Play((client, _, _) =>
        {
            Ask(client, "run.pause");
            for (var i = 0; i < 20; i++)
            {
                Ask(client, "run.step", ("ticks", i % 5 + 1));
                var hash = Ask(client, "state.hash").GetRawText();
                Thread.Sleep(2);
                Assert.Equal(hash, Ask(client, "state.hash").GetRawText());
            }

            while (Ask(client, "run.step", ("ticks", 10)).GetProperty("tick").GetInt64() < 90)
            {
            }
        }, "--replay-input", File("recorded.mfinput"), "--fail-on", "divergence");

        Assert.InRange(report.Replay!.Hashes, 60, 200);
    }

    [Fact]
    public void AWatchSendsWhatChanged() => Play((client, _, entity) =>
    {
        Ask(client, "run.pause");
        var watch = Ask(client, "watch.start", ("target", entity.ToString()), ("fields", "position,LocalTransform.Scale"));
        var first = watch.GetProperty("values").GetProperty("position").GetRawText();
        Assert.Null(client.Next(TimeSpan.FromMilliseconds(250))); // it stands still

        using (var other = Connect())
            Ask(other, "run.step", ("ticks", 5));
        var change = client.Next(TimeSpan.FromSeconds(10))!.Value.GetProperty("params");
        Assert.Equal(watch.GetProperty("watch").GetInt32(), change.GetProperty("watch").GetInt32());
        Assert.NotEqual(first, change.GetProperty("values").GetProperty("position").GetRawText());
        Ask(client, "watch.stop", ("watch", change.GetProperty("watch").GetInt32()));
    });

    [Fact]
    public void ItTellsTheLogAndTheReport() => Play((client, _, _) =>
    {
        Log.Warning("[Test] A hot potato.");
        var entry = Ask(client, "log.tail", ("level", "warning")).GetProperty("entries").EnumerateArray().Last();
        Assert.Equal("A hot potato.", entry.GetProperty("text").GetString());
        var since = Ask(client, "log.tail").GetProperty("last").GetInt64();
        Assert.Equal(0, Ask(client, "log.tail", ("since", since), ("level", "warning")).GetProperty("entries").GetArrayLength());

        Assert.Equal("DebugLinkTest", Ask(client, "report.snapshot").GetProperty("project").GetString());
        Assert.True(Ask(client, "profiler.summary", ("frames", 5)).GetProperty("frames").GetInt32() <= 5);
        Assert.All(client.Call("rpc.methods", []).EnumerateArray(), static m => Assert.NotEmpty(m.GetProperty("summary").GetString()!));
    });

    [Fact]
    public void WithoutTheTokenNothingIsAnswered() => Play((_, _, _) =>
    {
        var (port, _) = DebugClient.ReadFile(_folder)!.Value;
        Assert.Contains("token", Assert.Throws<InputException>(() => new DebugClient(port, "0123")).Message, StringComparison.Ordinal);

        // What a web page could send.
        using var socket = new TcpClient();
        socket.Connect(IPAddress.Loopback, port);
        socket.GetStream().Write(Encoding.UTF8.GetBytes("POST / HTTP/1.1\r\n\r\n{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"run.quit\"}\n"));
        using var reader = new StreamReader(socket.GetStream());
        Assert.Contains("-32700", reader.ReadLine(), StringComparison.Ordinal);
        Assert.True(IsClosed(reader));
    });

    private static bool IsClosed(StreamReader reader)
    {
        try
        {
            return reader.ReadLine() is null;
        }
        catch (IOException)
        {
            return true; // with a reset: it had not read everything
        }
    }

    /// <summary>A frame costs no allocation for an attached client, with a watch whose values change.</summary>
    [Fact]
    public void AnAttachedClientAllocatesNothing()
    {
        var report = Play((client, _, entity) =>
        {
            Ask(client, "watch.start", ("target", entity.ToString()), ("fields", "position,LocalTransform.Translation"));
            while (client.Next(TimeSpan.FromSeconds(10))!.Value.GetProperty("params").GetProperty("tick").GetInt64() < 300)
            {
                // By tick, not by time: a loop that sleeps runs 64 times a second on Windows.
            }
        }, "--fail-on", "alloc");
        Assert.InRange(report.Allocations.Frames, 100, int.MaxValue);
    }

    [Fact]
    public void WordsOfTheCommandLineAreValuesInOrderOrByName()
    {
        var values = DebugCommand.Values(["target", "field", "value"], ["inspect.set", "Player", "value=-3", "Vitals.Health"]);

        Assert.Equal(["target:\"Player\"", "value:-3", "field:\"Vitals.Health\""], values.Select(static v => $"{v.Name}:{v.Value.GetRawText()}"));
        Assert.Throws<UsageException>(() => DebugCommand.Values(["ticks?"], ["run.step", "1", "2"]));
    }
}
