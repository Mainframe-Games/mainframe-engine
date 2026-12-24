using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MainframeEngine.Ecs;
using MainframeEngine.EditorLink;

namespace MainframeEngine.Tests.Project;

internal static class Wait
{
    /// <summary>Polls <paramref name="condition"/> until it holds or <paramref name="seconds"/> pass.</summary>
    public static bool Until(Func<bool> condition, double seconds = 10)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed.TotalSeconds > seconds)
                return false;
            Thread.Sleep(5);
        }

        return true;
    }

    /// <summary>
    /// Like <see cref="For"/> but also matches messages already in <paramref name="seen"/> (messages of two connections
    /// interleave: a reconnect's hello may arrive before the old connection's Disconnected marker).
    /// </summary>
    public static EditorLinkMessage Any(EditorLinkServer server, List<EditorLinkMessage> seen, Func<EditorLinkMessage, bool> match, double seconds = 10)
    {
        foreach (var message in seen)
            if (match(message))
                return message;
        return For(server, seen, match, seconds);
    }

    /// <summary>Reads messages from <paramref name="server"/> into <paramref name="seen"/> until one matches.</summary>
    public static EditorLinkMessage For(EditorLinkServer server, List<EditorLinkMessage> seen, Func<EditorLinkMessage, bool> match, double seconds = 10)
    {
        EditorLinkMessage found = default;
        var ok = Until(() =>
        {
            while (server.TryRead(out var message))
            {
                seen.Add(message);
                if (match(message))
                {
                    found = message;
                    return true;
                }
            }

            return false;
        }, seconds);
        Assert.True(ok, $"No matching editor-link message; saw: {string.Join(", ", seen.Select(m => m.Type))}");
        return found;
    }
}

public sealed class EditorLinkProtocolTests
{
    private static EditorLinkMessage RoundTrip(Action<ArrayBufferWriter<byte>> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        write(buffer);
        var frame = buffer.WrittenSpan;
        Assert.True(EditorLinkProtocol.TryReadHeader(frame, out var length));
        Assert.Equal(frame.Length - EditorLinkProtocol.HeaderLength, length);
        Assert.True(EditorLinkProtocol.TryDecode(frame[EditorLinkProtocol.HeaderLength..], out var message));
        return message;
    }

    [Fact]
    public void EveryMessageRoundTrips()
    {
        var hello = new EditorLinkHello(EditorLinkProtocol.Version, 4242, "Space Game ✓", "1.2.3");
        Assert.Equal(hello, RoundTrip(b => EditorLinkProtocol.WriteHello(b, hello)).Hello);
        var welcome = RoundTrip(b => EditorLinkProtocol.WriteWelcome(b, EditorLinkProtocol.Version));
        Assert.Equal((EditorLinkMessageType.Welcome, EditorLinkProtocol.Version), (welcome.Type, welcome.EditorProtocolVersion));

        var entry = new LogEntry(Log.Level.Warning, new DateTime(2026, 10, 5, 1, 2, 3, DateTimeKind.Utc), "Audio", "naïve ✓ message", "OnReady", "/src/Player.cs", 77);
        var log = RoundTrip(b => EditorLinkProtocol.WriteLog(b, entry));
        Assert.Equal(EditorLinkMessageType.Log, log.Type);
        Assert.Equal(entry, log.Log);

        var status = new EditorLinkStatus(GameRunState.Paused, 123456789012UL, 59.5f, "Assets/Scenes/Main.mfscene");
        Assert.Equal(status, RoundTrip(b => EditorLinkProtocol.WriteStatus(b, status)).Status);
        Assert.Equal(17, RoundTrip(b => EditorLinkProtocol.WriteLogDropped(b, 17)).DroppedCount);
        Assert.Equal(-3, RoundTrip(b => EditorLinkProtocol.WriteGoodbye(b, -3)).ExitCode);

        var command = new EditorLinkCommand(EditorCommandKind.ReloadScene, "scn_0123456789ab");
        Assert.Equal(command, RoundTrip(b => EditorLinkProtocol.WriteCommand(b, command)).Command);
        Assert.Equal(new EditorLinkCommand(EditorCommandKind.Stop), RoundTrip(b => EditorLinkProtocol.WriteCommand(b, new EditorLinkCommand(EditorCommandKind.Stop))).Command);
    }

    [Fact]
    public void TreeSnapshotsRoundTripAndAreCutToFitAFrame()
    {
        EditorLinkTreeNode[] nodes = [new(0, "root", "Window"), new(1, "Main ✓", "Node2D"), new(2, new string('n', 60), new string('T', 70))];
        var tree = RoundTrip(b => EditorLinkProtocol.WriteTree(b, nodes, truncated: false));
        Assert.Equal(EditorLinkMessageType.Tree, tree.Type);
        Assert.False(tree.TreeTruncated);
        Assert.Equal(nodes[..2], tree.Tree![..2]);
        Assert.Equal((2, EditorLinkProtocol.MaxTreeNameLength, EditorLinkProtocol.MaxTreeNameLength),
            (tree.Tree[2].Depth, tree.Tree[2].Name.Length, tree.Tree[2].Type.Length));
        Assert.Equal(new EditorLinkCommand(EditorCommandKind.RequestTree), RoundTrip(b => EditorLinkProtocol.WriteCommand(b, new EditorLinkCommand(EditorCommandKind.RequestTree))).Command);

        // Past the cap: cut and flagged. The worst case (every name and type 48 three-byte characters) still fits a frame.
        var wide = new string('€', 80);
        var many = Enumerable.Range(0, EditorLinkProtocol.MaxTreeNodes + 5).Select(i => new EditorLinkTreeNode(i % 7, wide, wide)).ToArray();
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteTree(buffer, many, truncated: false);
        Assert.True(buffer.WrittenCount <= EditorLinkProtocol.MaxFrameLength + EditorLinkProtocol.HeaderLength);
        Assert.True(EditorLinkProtocol.TryDecode(buffer.WrittenSpan[EditorLinkProtocol.HeaderLength..], out var cut));
        Assert.True(cut.TreeTruncated);
        Assert.Equal(EditorLinkProtocol.MaxTreeNodes, cut.Tree!.Length);
        Assert.Equal(new string('€', EditorLinkProtocol.MaxTreeNameLength), cut.Tree[^1].Name);
    }

    [Fact]
    public void FramesAppendBackToBack()
    {
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteLogDropped(buffer, 1);
        EditorLinkProtocol.WriteGoodbye(buffer, 2);

        var span = buffer.WrittenSpan;
        Assert.True(EditorLinkProtocol.TryReadHeader(span, out var first));
        Assert.True(EditorLinkProtocol.TryDecode(span.Slice(4, first), out var a));
        span = span[(4 + first)..];
        Assert.True(EditorLinkProtocol.TryReadHeader(span, out var second));
        Assert.True(EditorLinkProtocol.TryDecode(span.Slice(4, second), out var b));
        Assert.Equal((EditorLinkMessageType.LogDropped, EditorLinkMessageType.Goodbye), (a.Type, b.Type));
        Assert.Equal(4 + second, span.Length);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData((uint)EditorLinkProtocol.MaxFrameLength + 1)]
    [InlineData(uint.MaxValue)]
    public void BadLengthsAreRejected(uint length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, length);
        Assert.False(EditorLinkProtocol.TryReadHeader(header, out _));
        Assert.False(EditorLinkProtocol.TryReadHeader(header.AsSpan(0, 3), out _));
    }

    [Fact]
    public void MalformedBodiesAreRejected()
    {
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteHello(buffer, new EditorLinkHello(1, 2, "p", "v"));
        var body = buffer.WrittenSpan[4..].ToArray();

        Assert.False(EditorLinkProtocol.TryDecode([], out _));
        Assert.False(EditorLinkProtocol.TryDecode(body.AsSpan(0, body.Length - 1), out _)); // truncated
        Assert.False(EditorLinkProtocol.TryDecode([.. body, 0], out _)); // trailing bytes
        Assert.False(EditorLinkProtocol.TryDecode([200, .. body[1..]], out _)); // unknown type
        Assert.False(EditorLinkProtocol.TryDecode([(byte)EditorLinkMessageType.Connected], out _)); // local-only types
        Assert.False(EditorLinkProtocol.TryDecode([(byte)EditorLinkMessageType.Welcome, 3, 0], out _)); // truncated welcome
        Assert.False(EditorLinkProtocol.TryDecode([(byte)EditorLinkMessageType.Command, 99, 0, 0, 0, 0], out _)); // unknown command
        Assert.False(EditorLinkProtocol.TryDecode([(byte)EditorLinkMessageType.Command, 1, 2, 0, 0, 0, 0xC3, 0x28], out _)); // invalid UTF-8
        Assert.False(EditorLinkProtocol.TryDecode([(byte)EditorLinkMessageType.Command, 1, 255, 255, 255, 255], out _)); // string past the end

        buffer.Clear();
        EditorLinkProtocol.WriteLog(buffer, new LogEntry(Log.Level.Info, DateTime.UtcNow, "", "", "", "", 0));
        var log = buffer.WrittenSpan[4..].ToArray();
        log[1] = (byte)(Log.Level.Info | Log.Level.Error);
        Assert.False(EditorLinkProtocol.TryDecode(log, out _)); // not a single level
    }

    [Theory]
    [InlineData(Log.Level.Info | Log.Level.Error, Log.Level.Error)]
    [InlineData(Log.Level.Debug | Log.Level.Verbose, Log.Level.Debug)]
    [InlineData(Log.Level.None, Log.Level.Info)]
    [InlineData(Log.Level.Verbose, Log.Level.Info)]
    [InlineData(Log.Level.Fatal, Log.Level.Fatal)]
    public void HandBuiltEntriesWithOddLevelsAreSentAsOneSeverity(Log.Level level, Log.Level sent)
    {
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteLog(buffer, new LogEntry(level, DateTime.UtcNow, "", "odd", "", "", 0));

        Assert.True(EditorLinkProtocol.TryDecode(buffer.WrittenSpan[4..], out var message)); // the receiver keeps the link
        Assert.Equal(sent, message.Log.Level);
    }

    [Fact]
    public void HugeMessagesAreTruncatedToFitAFrame()
    {
        var huge = new string('é', EditorLinkProtocol.MaxFrameLength);
        var entry = new LogEntry(Log.Level.Error, DateTime.UtcNow, "", huge, "", "", 0);
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteLog(buffer, entry);

        Assert.True(buffer.WrittenCount <= EditorLinkProtocol.MaxFrameLength + 4);
        Assert.True(EditorLinkProtocol.TryReadHeader(buffer.WrittenSpan, out _));
        Assert.True(EditorLinkProtocol.TryDecode(buffer.WrittenSpan[4..], out var message));
        Assert.StartsWith("éééé", message.Log.Message, StringComparison.Ordinal);
        Assert.True(message.Log.Message.Length < huge.Length);
    }

    [Fact]
    public void RecordingMessagesRoundTrip()
    {
        var started = new EditorLinkRecording(EditorLinkRecordingState.Started, "/u/recordings/forest-20261013-101500.mp4", 0f, 0, 0, "");
        var stopped = new EditorLinkRecording(EditorLinkRecordingState.Stopped, "/u/r.mp4", 83.25f, 2, 11, "");
        var failed = new EditorLinkRecording(EditorLinkRecordingState.Failed, "/u/r.mp4", 0f, 0, 0, "ffmpeg was not found.");
        foreach (var recording in new[] { started, stopped, failed })
        {
            var message = RoundTrip(b => EditorLinkProtocol.WriteRecording(b, recording));
            Assert.Equal(EditorLinkMessageType.Recording, message.Type);
            Assert.Equal(recording, message.Recording);
        }
    }

    [Fact]
    public void RecordingCommandsRoundTrip()
    {
        var start = new EditorLinkCommand(EditorCommandKind.StartRecording, "/u/recordings/a.mp4");
        var stop = new EditorLinkCommand(EditorCommandKind.StopRecording);
        Assert.Equal(start, RoundTrip(b => EditorLinkProtocol.WriteCommand(b, start)).Command);
        Assert.Equal(stop, RoundTrip(b => EditorLinkProtocol.WriteCommand(b, stop)).Command);
    }

    [Fact]
    public void AnUnknownRecordingStateIsRejected()
    {
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteRecording(buffer, new EditorLinkRecording(EditorLinkRecordingState.Failed, "p", 0f, 0, 0, "e"));
        var body = buffer.WrittenSpan[EditorLinkProtocol.HeaderLength..].ToArray();
        body[1] = 9; // state byte
        Assert.False(EditorLinkProtocol.TryDecode(body, out _));
    }

    [Fact]
    public void ProtocolVersionIsEight()
    {
        Assert.Equal(8, EditorLinkProtocol.Version); // 5: CrashReport (G15), profiler (G10) · 6: adaptive music · 7: entities · 8: music of entities
        Assert.Equal(7, EditorLinkProtocol.EntitiesVersion);
        Assert.Equal(8, EditorLinkProtocol.MusicVersion);
    }

    [Fact]
    public void EntityMessagesRoundTripAndFitAFrame()
    {
        ArchetypeInfo[] archetypes = [new(3, "LocalTransform, Networked", 1200, 4, 65536), new(0, "", 1, 1, 16384)];
        Assert.Equal(archetypes, RoundTrip(b => EditorLinkProtocol.WriteArchetypes(b, archetypes)).Archetypes);
        EditorLinkEntity[] entities = [new(Entity.FromBits((2UL << 32) | 7), "lamp/bulb"), new(Entity.FromBits(1UL << 32), "")];
        Assert.Equal(entities, RoundTrip(b => EditorLinkProtocol.WriteEntities(b, entities)).Entities);
        var values = new EditorLinkEntityValues(entities[0].Entity, "lamp/bulb",
            [new("Parent", [new("Value", "0v1", entities[1].Entity)]), new("Burning", [])]);
        Assert.Equivalent(values, RoundTrip(b => EditorLinkProtocol.WriteEntity(b, values)).Entity, strict: true);

        // The worst of each: cut, and within a frame.
        var wide = new string('€', 3000);
        var field = new ComponentFieldInfo(wide, wide);
        Assert.Equal(EditorLinkProtocol.MaxArchetypes,
            RoundTrip(b => EditorLinkProtocol.WriteArchetypes(b, [.. Enumerable.Repeat(new ArchetypeInfo(1, wide, 1, 1, 1), 999)])).Archetypes!.Length);
        Assert.Equal(EditorLinkProtocol.MaxEntities,
            RoundTrip(b => EditorLinkProtocol.WriteEntities(b, [.. Enumerable.Repeat(new EditorLinkEntity(default, wide), 9999)])).Entities!.Length);
        var many = new EditorLinkEntityValues(default, wide, [.. Enumerable.Range(0, 256).Select(_ => new ComponentValueInfo(wide, [.. Enumerable.Repeat(field, 9)]))]);
        Assert.Equal(256, RoundTrip(b => EditorLinkProtocol.WriteEntity(b, many)).Entity!.Components.Length);
    }

    [Fact]
    public void MusicMessagesRoundTrip()
    {
        EditorLinkMusicInstance[] instances =
        [
            new()
            {
                Player = Entity.FromBits((2UL << 32) | 7),
                Name = "level/music",
                Music = "mus_0123456789ab",
                Song = "sng_ba9876543210",
                Section = "combat",
                Bar = 3,
                Beat = 2,
                Seconds = 4.25f,
                Pending = "explore",
                PendingSeconds = 1.5f,
                Parameters = [("intensity", 0.75f), ("area", 1f)],
                Layers = [("main", 0f), ("perc", -12.5f)],
            },
            new() { Player = Entity.FromBits(1UL << 32), Music = "mus_000000000001", PendingSeconds = -1f },
        ];
        var message = RoundTrip(b => EditorLinkProtocol.WriteMusic(b, instances));
        Assert.Equal(EditorLinkMessageType.Music, message.Type);
        Assert.Equal(2, message.Music!.Length);
        Assert.Equivalent(instances[0], message.Music[0]);
        Assert.Equivalent(instances[1], message.Music[1]);
        Assert.Empty(RoundTrip(b => EditorLinkProtocol.WriteMusic(b, [])).Music!);

        // More than the cap: only the first eight are sent.
        var many = Enumerable.Range(0, 12).Select(i => new EditorLinkMusicInstance { Name = "M" + i }).ToArray();
        Assert.Equal(EditorLinkProtocol.MaxMusicInstances, RoundTrip(b => EditorLinkProtocol.WriteMusic(b, many)).Music!.Length);
    }

    [Fact]
    public void MusicCommandsRoundTripAndAreUnknownBeforeVersionSix()
    {
        foreach (var kind in new[] { EditorCommandKind.WatchMusic, EditorCommandKind.UnwatchMusic, EditorCommandKind.SetMusicParameter,
                     EditorCommandKind.TriggerMusicStinger, EditorCommandKind.GoToMusicSection, EditorCommandKind.ReloadMusic })
        {
            var command = new EditorLinkCommand(kind, "4294967303\nintensity\n0.5");
            Assert.Equal(command, RoundTrip(b => EditorLinkProtocol.WriteCommand(b, command)).Command);
            Assert.True((byte)kind > (byte)EditorCommandKind.ProfilerStop); // a version 5 decoder refuses them: the editor must not send them
        }
    }

    [Fact]
    public void AMalformedMusicMessageIsRejected()
    {
        var buffer = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteMusic(buffer, [new EditorLinkMusicInstance { Name = "M", Parameters = [("a", 1f)] }]);
        var body = buffer.WrittenSpan[EditorLinkProtocol.HeaderLength..].ToArray();
        Assert.False(EditorLinkProtocol.TryDecode(body.AsSpan(0, body.Length - 2), out _)); // truncated
        body[1] = EditorLinkProtocol.MaxMusicInstances + 1; // count over the cap
        Assert.False(EditorLinkProtocol.TryDecode(body, out _));
    }
}

public sealed class EditorLinkConnectionTests
{
    private static readonly EditorLinkHello Hello = new(EditorLinkProtocol.Version, Environment.ProcessId, "LinkTest", "0.0.0-dev");

    private static LogEntry Entry(string message) => new(Log.Level.Info, DateTime.UtcNow, "Test", message, "M", "F.cs", 1);

    [Fact]
    public void GameStreamsLogsAndStatusAndReceivesCommands()
    {
        using var server = new EditorLinkServer();
        using var client = new EditorLinkClient(server.Port, Hello);
        var seen = new List<EditorLinkMessage>();

        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Connected);
        Assert.Equal(Hello, Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello).Hello);
        Assert.True(Wait.Until(() => client.IsConnected));

        for (var i = 0; i < 500; i++)
            Assert.True(client.TryEnqueueLog(Entry("line " + i)));
        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Log && m.Log.Message == "line 499");
        Assert.Equal(Enumerable.Range(0, 500).Select(i => "line " + i),
            seen.Where(m => m.Type == EditorLinkMessageType.Log).Select(m => m.Log.Message)); // in order, none lost

        client.ReportStatus(new EditorLinkStatus(GameRunState.Running, 1, 60, "a"));
        client.ReportStatus(new EditorLinkStatus(GameRunState.Paused, 2, 60, "b"));
        var status = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Status && m.Status.Frame == 2).Status;
        Assert.Equal(GameRunState.Paused, status.State);

        Assert.Equal(1, server.SendCommand(new EditorLinkCommand(EditorCommandKind.Pause)));
        Assert.Equal(1, server.SendCommand(new EditorLinkCommand(EditorCommandKind.ReloadScene, "Assets/x.mfscene")));
        var commands = new List<EditorLinkCommand>();
        Assert.True(Wait.Until(() =>
        {
            while (client.TryReceiveCommand(out var c))
                commands.Add(c);
            return commands.Count == 2;
        }));
        Assert.Equal([new EditorLinkCommand(EditorCommandKind.Pause), new EditorLinkCommand(EditorCommandKind.ReloadScene, "Assets/x.mfscene")], commands);

        Assert.True(client.SendGoodbye(3, TimeSpan.FromSeconds(5)));
        Assert.Equal(3, Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Goodbye).ExitCode);
        client.Dispose();
        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Disconnected);
        Assert.Equal(0, server.SendCommand(new EditorLinkCommand(EditorCommandKind.Stop)));
    }

    [Fact]
    public void RecordingEventsReachTheEditorInOrderAndAreNeverCoalesced()
    {
        using var server = new EditorLinkServer();
        using var client = new EditorLinkClient(server.Port, Hello);
        var seen = new List<EditorLinkMessage>();
        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello);

        var started = new EditorLinkRecording(EditorLinkRecordingState.Started, "/r/a.mp4", 0f, 0, 0, "");
        var stopped = new EditorLinkRecording(EditorLinkRecordingState.Stopped, "/r/a.mp4", 12.5f, 3, 7, "");
        client.SendRecording(started);
        client.SendRecording(stopped);

        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Recording && m.Recording.State == EditorLinkRecordingState.Stopped);
        Assert.Equal([started, stopped], seen.Where(m => m.Type == EditorLinkMessageType.Recording).Select(m => m.Recording));
    }

    [Fact]
    public void TheGameReconnectsAfterTheEditorRestartsAndSendsWhatQueuedMeanwhile()
    {
        int port;
        using var client = CreateClientWithServer(out var first, out port);
        var seen = new List<EditorLinkMessage>();
        Wait.For(first, seen, m => m.Type == EditorLinkMessageType.Hello);
        first.Dispose();
        Assert.True(Wait.Until(() => !client.IsConnected));

        for (var i = 0; i < 10; i++)
            Assert.True(client.TryEnqueueLog(Entry("while down " + i)));

        using var second = new EditorLinkServer(port);
        var again = new List<EditorLinkMessage>();
        Wait.For(second, again, m => m.Type == EditorLinkMessageType.Hello);
        Wait.For(second, again, m => m.Type == EditorLinkMessageType.Log && m.Log.Message == "while down 9");
        Assert.Equal(10, again.Count(m => m.Type == EditorLinkMessageType.Log));
        Assert.Equal(2, client.ConnectionCount);
    }

    private static EditorLinkClient CreateClientWithServer(out EditorLinkServer server, out int port)
    {
        server = new EditorLinkServer();
        port = server.Port;
        return new EditorLinkClient(port, Hello);
    }

    [Fact]
    public void TheGameReconnectsWhenTheEditorDropsTheConnection()
    {
        using var server = new EditorLinkServer();
        using var client = new EditorLinkClient(server.Port, Hello);
        var seen = new List<EditorLinkMessage>();
        var firstId = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello).GameId;

        server.Disconnect();
        Wait.Any(server, seen, m => m.Type == EditorLinkMessageType.Disconnected && m.GameId == firstId);
        Wait.Any(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.GameId != firstId); // a fresh hello on the new connection
        Assert.True(Wait.Until(() => client.ConnectionCount == 2), $"connections {client.ConnectionCount}; saw {string.Join(", ", seen.Select(m => $"{m.Type}#{m.GameId}:{m.Hello.ProjectName}"))}");
        Assert.True(client.TryEnqueueLog(Entry("after reconnect")));
        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Log && m.Log.Message == "after reconnect");
    }

    [Fact]
    public void AStalledEditorNeverBlocksTheGameAndDropsAreReported()
    {
        // An "editor" that accepts but does not read: the socket buffers fill, then the client's queue.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new EditorLinkClient(port, Hello, queueCapacity: 64);
        using var socket = listener.AcceptSocket();
        var welcome = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteWelcome(welcome, EditorLinkProtocol.Version);
        socket.Send(welcome.WrittenSpan);
        Assert.True(Wait.Until(() => client.IsConnected));

        var message = new string('x', 4096);
        var stopwatch = Stopwatch.StartNew();
        var accepted = 0;
        for (var i = 0; i < 20_000; i++)
            if (client.TryEnqueueLog(Entry(message)))
                accepted++;
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Enqueueing took {stopwatch.Elapsed}");
        Assert.True(client.DroppedLogCount > 0);
        Assert.Equal(20_000, accepted + client.DroppedLogCount);

        // Start reading: every accepted entry arrives and the drops are reported. Not necessarily in that order: the client
        // reports whenever its queue empties, so if it caught up mid-burst (this thread descheduled) and nothing dropped
        // after, the entries accepted since then follow the last report.
        using var stream = new NetworkStream(socket);
        var header = new byte[4];
        var logs = 0;
        long reported = 0;
        var deadline = Stopwatch.StartNew();
        while ((reported < client.DroppedLogCount || logs < accepted) && deadline.Elapsed < TimeSpan.FromSeconds(20))
        {
            stream.ReadExactly(header);
            Assert.True(EditorLinkProtocol.TryReadHeader(header, out var length));
            var body = new byte[length];
            stream.ReadExactly(body);
            Assert.True(EditorLinkProtocol.TryDecode(body, out var frame));
            if (frame.Type == EditorLinkMessageType.Log)
                logs++;
            else if (frame.Type == EditorLinkMessageType.LogDropped)
                reported += frame.DroppedCount;
        }

        Assert.Equal(client.DroppedLogCount, reported);
        Assert.Equal(accepted, logs);
    }

    [Fact]
    public void LogsWaitForTheWelcomeAndAnUnansweredConnectionIsRetried()
    {
        // A listener nobody serves (a closed editor's, kept alive by a child process that inherited it) completes handshakes
        // but never welcomes.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new EditorLinkClient(((IPEndPoint)listener.LocalEndpoint).Port, Hello);
        Assert.True(client.TryEnqueueLog(Entry("held")));

        using (var unanswered = new NetworkStream(listener.AcceptSocket(), ownsSocket: true))
        {
            Assert.Equal(EditorLinkMessageType.Hello, ReadFrame(unanswered).Type);
            Assert.True(Wait.Until(listener.Pending, seconds: EditorLinkClient.WelcomeTimeoutMilliseconds / 1000.0 + 10)); // retried
            Assert.Equal(0, unanswered.Read(new byte[1])); // closed, with nothing but the hello sent
        }

        Assert.False(client.IsConnected);
        Assert.Equal(0, client.ConnectionCount);
        using var answered = new NetworkStream(listener.AcceptSocket(), ownsSocket: true);
        var welcome = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteWelcome(welcome, EditorLinkProtocol.Version);
        answered.Write(welcome.WrittenSpan);
        Assert.Equal(EditorLinkMessageType.Hello, ReadFrame(answered).Type);
        Assert.Equal("held", ReadFrame(answered).Log.Message);
        Assert.True(client.IsConnected);
        Assert.Equal(1, client.ConnectionCount);
    }

    private static EditorLinkMessage ReadFrame(NetworkStream stream)
    {
        var header = new byte[EditorLinkProtocol.HeaderLength];
        stream.ReadExactly(header);
        Assert.True(EditorLinkProtocol.TryReadHeader(header, out var length));
        var body = new byte[length];
        stream.ReadExactly(body);
        Assert.True(EditorLinkProtocol.TryDecode(body, out var message));
        return message;
    }

    [Fact]
    public void LoggingWhileNoEditorListensNeverBlocks()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var client = new EditorLinkClient(port, Hello, queueCapacity: 100);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
            client.TryEnqueueLog(Entry("nobody listens"));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));
        Assert.False(client.IsConnected);
        Assert.Equal(10_000 - 100, client.DroppedLogCount);
        Assert.False(client.TryReceiveCommand(out _));
        Assert.False(client.SendGoodbye(0, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void LoggingDoesNotCutTheReconnectBackOffShort()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var client = new EditorLinkClient(port, Hello, queueCapacity: 100);
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(1.5))
        {
            client.TryEnqueueLog(Entry("noise")); // each one signals the client thread
            client.ReportStatus(new EditorLinkStatus(GameRunState.Running, 1, 60, ""));
            Thread.Sleep(1);
        }

        // 100 ms doubling: ~5 attempts in 1.5 s (one per log line would be hundreds).
        Assert.InRange(client.ConnectAttempts, 1, 8);
    }

    [Fact]
    public void AGameThatStopsReadingDoesNotStallCommandsToOtherGames()
    {
        using var server = new EditorLinkServer();
        var seen = new List<EditorLinkMessage>();
        using var good = new EditorLinkClient(server.Port, Hello with { ProjectName = "Good" });
        var goodId = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.Hello.ProjectName == "Good").GameId;

        // A "game" that says hello and then never reads: its socket buffers fill up.
        using var stalled = new TcpClient();
        stalled.ReceiveBufferSize = 1024;
        stalled.Connect(IPAddress.Loopback, server.Port);
        var hello = new ArrayBufferWriter<byte>();
        EditorLinkProtocol.WriteHello(hello, Hello with { ProjectName = "Stalled" });
        stalled.GetStream().Write(hello.WrittenSpan);
        var stalledId = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.Hello.ProjectName == "Stalled").GameId;

        var flood = new Thread(() =>
        {
            var big = new EditorLinkCommand(EditorCommandKind.ReloadScene, new string('x', 60_000));
            while (server.SendCommand(stalledId, big))
            {
            }
        })
        { IsBackground = true };
        flood.Start();
        Thread.Sleep(200); // let the flood block in a write

        var stopwatch = Stopwatch.StartNew();
        Assert.True(server.SendCommand(goodId, new EditorLinkCommand(EditorCommandKind.Ping)));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"a command to another game took {stopwatch.Elapsed}");
        Assert.True(Wait.Until(() => good.TryReceiveCommand(out var c) && c.Kind == EditorCommandKind.Ping));

        // The stalled game's write times out and that game is dropped.
        Assert.True(flood.Join(TimeSpan.FromSeconds(EditorLinkServer.SendTimeoutMilliseconds / 1000.0 + 10)));
        Assert.Equal(stalledId, Wait.Any(server, seen, m => m.Type == EditorLinkMessageType.Disconnected && m.GameId == stalledId).GameId);
        Assert.Contains(goodId, server.ConnectedGames);
    }

    [Fact]
    public void AGarbagePeerIsDroppedAndTheNextGameConnects()
    {
        using var server = new EditorLinkServer();
        var seen = new List<EditorLinkMessage>();
        using (var garbage = new TcpClient())
        {
            garbage.Connect(IPAddress.Loopback, server.Port);
            garbage.GetStream().Write([0xFF, 0xFF, 0xFF, 0xFF, 1, 2, 3]);
            Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Disconnected);
        }

        using var client = new EditorLinkClient(server.Port, Hello);
        Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello);
        Assert.True(server.IsConnected);
    }

    [Fact]
    public void SeveralGamesConnectAtOnceAndAreAddressedById()
    {
        using var server = new EditorLinkServer();
        var seen = new List<EditorLinkMessage>();
        using var first = new EditorLinkClient(server.Port, Hello with { ProjectName = "Server" });
        var firstId = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.Hello.ProjectName == "Server").GameId;
        using var second = new EditorLinkClient(server.Port, Hello with { ProjectName = "Client" });
        var secondId = Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.Hello.ProjectName == "Client").GameId;

        Assert.NotEqual(firstId, secondId);
        Assert.Equal(2, seen.Count(m => m.Type == EditorLinkMessageType.Connected));
        Assert.Equal([firstId, secondId], server.ConnectedGames.Order());

        Assert.True(first.TryEnqueueLog(Entry("from server")));
        Assert.Equal(firstId, Wait.For(server, seen, m => m.Type == EditorLinkMessageType.Log && m.Log.Message == "from server").GameId);

        Assert.True(server.SendCommand(secondId, new EditorLinkCommand(EditorCommandKind.Pause)));
        Assert.True(Wait.Until(() => second.TryReceiveCommand(out var c) && c.Kind == EditorCommandKind.Pause));
        Assert.False(first.TryReceiveCommand(out _));

        Assert.Equal(2, server.SendCommand(new EditorLinkCommand(EditorCommandKind.Ping)));
        Assert.True(Wait.Until(() => first.TryReceiveCommand(out var c) && c.Kind == EditorCommandKind.Ping));

        server.Disconnect(firstId);
        Wait.Any(server, seen, m => m.Type == EditorLinkMessageType.Disconnected && m.GameId == firstId);
        var reconnected = Wait.Any(server, seen, m => m.Type == EditorLinkMessageType.Hello && m.Hello.ProjectName == "Server" && m.GameId != firstId).GameId;
        Assert.True(reconnected > secondId); // a new connection gets a new id
        Assert.False(server.SendCommand(firstId, new EditorLinkCommand(EditorCommandKind.Stop)));
    }
}

/// <summary>
/// A connection closed under a reader or writer reports <see cref="IOException"/> (what every caller handles), never the
/// <see cref="InvalidOperationException"/> a <see cref="NetworkStream"/> throws when it is closed mid-call: that escaped the
/// client's reader thread on CI and took the process down.
/// </summary>
public sealed class FramedConnectionCloseTests
{
    private static (Socket Client, Socket Server, TcpListener Listener) Pair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        return (client, listener.AcceptSocket(), listener);
    }

    [Fact]
    public void ReadingOrWritingAStreamThatNoLongerAllowsItIsAClosedConnection()
    {
        // A NetworkStream that cannot read or write throws exactly what one being disposed on another thread throws.
        var (client, server, listener) = Pair();
        using (listener.Server)
        using (server)
        {
            using var writeOnly = new FramedConnection(client, new NetworkStream(client, FileAccess.Write, ownsSocket: false));
            var read = Assert.Throws<IOException>(() => writeOnly.ReadFrame(out _));
            Assert.IsType<InvalidOperationException>(read.InnerException);

            using var readOnly = new FramedConnection(client, new NetworkStream(client, FileAccess.Read, ownsSocket: false));
            var write = Assert.Throws<IOException>(() => readOnly.Write([1, 2, 3]));
            Assert.IsType<InvalidOperationException>(write.InnerException);
            listener.Stop();
        }
    }

    [Fact]
    public void DisposingUnderABlockedReaderEndsItWithAnExceptionTheCallersHandle()
    {
        for (var round = 0; round < 50; round++)
        {
            var (client, server, listener) = Pair();
            using (server)
            {
                var connection = new FramedConnection(client);
                server.Send([0, 0]); // half a header: the reader blocks inside the frame, where the race happened
                Exception? caught = null;
                var reader = new Thread(() =>
                {
                    try
                    {
                        connection.ReadFrame(out _);
                    }
                    catch (Exception e)
                    {
                        caught = e;
                    }
                });
                reader.Start();
                Thread.Sleep(round % 5); // vary where the reader is when the connection closes
                connection.Dispose();
                Assert.True(reader.Join(TimeSpan.FromSeconds(5)));
                Assert.True(caught is null or IOException or SocketException or ObjectDisposedException, $"round {round}: {caught}");
                listener.Stop();
            }
        }
    }
}

/// <summary>
/// The server's accept loop must not wait for the thread pool: a game that is not welcomed within
/// <see cref="EditorLinkClient.WelcomeTimeoutMilliseconds"/> hangs up and reconnects, and the editor then lists the stale
/// connection as a game. Windows CI showed it as a third game connecting and as a crash report lost before the goodbye.
/// </summary>
[Collection(nameof(SerialThreadPool))]
public sealed class EditorLinkStarvedPoolTests
{
    private static readonly EditorLinkHello Hello = new(EditorLinkProtocol.Version, Environment.ProcessId, "LinkTest", "0.0.0-dev");

    [Fact]
    public void AGameIsWelcomedWhileTheThreadPoolIsBusy()
    {
        ThreadPool.GetMinThreads(out var workers, out _);
        var release = new ManualResetEventSlim();
        for (var i = 0; i < workers * 4; i++)
            ThreadPool.UnsafeQueueUserWorkItem(static r => ((ManualResetEventSlim)r!).Wait(), release);

        bool welcomed;
        var server = new EditorLinkServer();
        var client = new EditorLinkClient(server.Port, Hello);
        try
        {
            welcomed = Wait.Until(() => client.IsConnected, seconds: EditorLinkClient.WelcomeTimeoutMilliseconds / 1000.0);
        }
        finally
        {
            release.Set(); // before the disposes, whichever way the test went
            client.Dispose();
            server.Dispose();
        }

        Assert.True(welcomed);
        Assert.Equal(1, client.ConnectionCount);
    }
}

[CollectionDefinition(nameof(SerialThreadPool), DisableParallelization = true)]
public sealed class SerialThreadPool;
