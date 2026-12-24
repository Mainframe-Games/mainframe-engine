using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>Disconnect cleanup, version/fingerprint rejection, timeouts and kicks.</summary>
public sealed class ConnectionLifecycleTests
{
    [Fact]
    public void ClientsCompleteTheHandshakeAndGetPeerIds()
    {
        using var net = new NetHarness();
        var joined = new List<PeerId>();
        net.Server.PeerJoined += joined.Add;
        var connected = 0;

        var a = net.AddClient(api => api.ConnectedToServer += () => connected++);
        var b = net.AddClient(api => api.ConnectedToServer += () => connected++);
        Assert.False(a.Api.IsConnected);
        Assert.Equal(MultiplayerApi.UnassignedPeerId, a.Api.LocalPeerId);
        net.StepUntil(() => a.Api.IsConnected && b.Api.IsConnected);

        Assert.Equal(2, connected);
        Assert.Equal([a.Api.LocalPeerId, b.Api.LocalPeerId], joined);
        Assert.NotEqual(a.Api.LocalPeerId, b.Api.LocalPeerId);
        Assert.NotEqual(MultiplayerApi.ServerPeerId, a.Api.LocalPeerId);
        Assert.Equal(joined, net.Server.ConnectedPeers.ToArray());
        Assert.True(net.Server.IsServer);
        Assert.True(a.Api.IsClient);
        Assert.False(a.Api.IsServer);
        Assert.Equal(MultiplayerApi.DefaultTickRate, a.Api.ServerTickRate);
        Assert.Equal(net.Server.ReplicationFingerprint, a.Api.ReplicationFingerprint);
    }

    [Fact]
    public void TheServerIsToldWhoLeftAndWhy()
    {
        using var net = new NetHarness();
        var leaving = net.Join();
        var staying = net.Join();
        var left = new List<(PeerId, DisconnectReason)>();
        net.Server.PeerLeft += (peer, reason) => left.Add((peer, reason));
        var leavingId = leaving.Api.LocalPeerId;

        leaving.Api.Stop();
        Assert.Equal(MultiplayerMode.Offline, leaving.Api.Mode);
        net.Step(3);

        Assert.Equal((leavingId, DisconnectReason.Shutdown), Assert.Single(left));
        Assert.Equal([staying.Api.LocalPeerId], net.Server.ConnectedPeers.ToArray());
        Assert.False(net.Server.GetPeerStats(leavingId, out _));
    }

    [Fact]
    public void BandwidthStatsAreReported()
    {
        using var net = NetHarness.WithTanks();
        var client = net.Join();
        var tanks = Enumerable.Range(0, 10).Select(_ => net.SpawnTank()).ToArray();
        for (var frame = 0; frame < 120; frame++)
        {
            foreach (var tank in tanks)
                net.ServerTree.World.Get<LocalTransform>(tank).Translation.X += 0.01f;
            net.Step();
        }

        var server = net.Server.Stats;
        var clientStats = client.Api.Stats;
        Assert.True(server.BytesSent > 0);
        Assert.True(server.SendBytesPerSecond > 0);
        Assert.True(clientStats.ReceiveBytesPerSecond > 0);
        Assert.True(clientStats.SendBytesPerSecond > 0); // acks
        Assert.InRange(server.Snapshots, 55, 65); // ~30 Hz for 2 s
        Assert.Equal((20, 20), (server.NetworkedEntities, clientStats.NetworkedEntities));
        Assert.Equal(10, clientStats.Spawns);
        Assert.True(net.Server.GetPeerStats(client.Api.LocalPeerId, out var peer));
        Assert.True(peer.Ready);
        Assert.True(peer.BytesSent > server.LastSnapshotBytes);
        Assert.True(peer.SnapshotsSent > 0);
        Assert.True(peer.RoundTripTime > 0);
        Assert.False(net.Server.GetPeerStats(new PeerId(999), out _));
    }

    [Fact]
    public void TickRateIsConfigurable()
    {
        using var net = new NetHarness(configure: api => api.TickRate = 10);
        var client = net.Join();
        var start = net.Server.Stats.Snapshots;
        net.Step(60);
        Assert.InRange(net.Server.Stats.Snapshots - start, 9, 11);
        Assert.Equal(10, client.Api.ServerTickRate);
        Assert.Throws<ArgumentOutOfRangeException>(() => net.Server.TickRate = 0);
    }

    [Fact]
    public void KickedClientsAreToldWhy()
    {
        using var net = new NetHarness();
        var client = net.Join();
        var reasons = new List<DisconnectReason>();
        client.Api.Disconnected += reasons.Add;
        var left = new List<DisconnectReason>();
        net.Server.PeerLeft += (_, reason) => left.Add(reason);

        net.Server.Kick(client.Api.LocalPeerId);
        net.Server.Kick(client.Api.LocalPeerId); // once is enough
        net.Step(2);
        Assert.Equal([DisconnectReason.Kicked], reasons);
        Assert.Equal([DisconnectReason.Kicked], left);
        Assert.Empty(net.Server.ConnectedPeers.ToArray());
        net.Server.Kick(new PeerId(12345)); // unknown: ignored
    }

    [Fact]
    public void AMismatchedMessageRegistryIsRefusedAtConnect()
    {
        using var net = new NetHarness();
        var joined = 0;
        net.Server.PeerJoined += _ => joined++;
        var reasons = new List<DisconnectReason>();
        // Protocol version 2 on the client: its registry fingerprint differs.
        var client = net.AddClient(api => api.Disconnected += reasons.Add, messages: new MessageRegistry(protocolVersion: 2));
        net.Step(5);

        Assert.Equal([DisconnectReason.ProtocolMismatch], reasons);
        Assert.Equal(0, joined);
        Assert.False(client.Api.IsConnected);
        Assert.Equal(MultiplayerMode.Offline, client.Api.Mode);
    }

    [Fact]
    public void ConnectionsThatNeverSayHelloTimeOut()
    {
        using var net = new NetHarness(configure: api => api.HandshakeTimeout = 0.5f);
        // A raw transport that connects with the right registry fingerprint but speaks no multiplayer protocol.
        var registry = new MessageRegistry();
        var api = new MultiplayerApi(new SceneTree(), registry); // registers the same engine messages
        var endpoint = (LoopbackTransport)net.Server.Bus!.Transport;
        using var silent = new MessageBus(endpoint.ConnectClient(registry.Fingerprint), registry);
        var reasons = new List<DisconnectReason>();
        silent.PeerDisconnected += (_, reason) => reasons.Add(reason);

        for (var frame = 0; frame < 60 && reasons.Count == 0; frame++)
        {
            net.Step();
            silent.Poll();
        }

        Assert.Equal([DisconnectReason.Timeout], reasons);
        api.Dispose();
    }

    [Fact]
    public void SilentClientsTimeOutOnTheServer()
    {
        using var net = new NetHarness(configure: api => api.PeerTimeout = 1f);
        var frozen = net.Join();
        var alive = net.Join();
        var left = new List<(PeerId, DisconnectReason)>();
        net.Server.PeerLeft += (peer, reason) => left.Add((peer, reason));

        frozen.Ticking = false; // stops acknowledging
        net.Step(90);
        Assert.Equal((frozen.Api.LocalPeerId, DisconnectReason.Timeout), Assert.Single(left));
        Assert.Equal([alive.Api.LocalPeerId], net.Server.ConnectedPeers.ToArray());
    }

    [Fact]
    public void ClientsGiveUpWhenTheHandshakeNeverCompletes()
    {
        // A server that accepts the connection but never answers the hello.
        var serverRegistry = new MessageRegistry();
        using var serverApi = new MultiplayerApi(new SceneTree(), serverRegistry);
        var endpoint = LoopbackTransport.CreateServer();
        using var mute = new MessageBus(endpoint, serverRegistry);

        var tree = NetHarness.CreateTree();
        using var api = MultiplayerApi.Attach(tree);
        api.HandshakeTimeout = 0.5f;
        var reasons = new List<DisconnectReason>();
        api.Disconnected += reasons.Add;
        api.StartClient(endpoint.ConnectClient(api.Messages.Fingerprint));

        var time = new GameTime { DeltaTime = NetHarness.FrameTime };
        for (var frame = 0; frame < 60; frame++)
        {
            mute.Poll();
            tree.Tick(time);
        }

        Assert.Equal([DisconnectReason.Timeout], reasons);
        Assert.Equal(MultiplayerMode.Offline, api.Mode);
        Assert.True(api.IsServer); // offline is its own authority again (Godot's rule)
        mute.Poll();
        Assert.Empty(mute.Peers.ToArray()); // the client hung up on the server
        tree.Shutdown();
    }

    [Fact]
    public void StartingTwiceOrOnTheWrongTransportThrows()
    {
        var tree = NetHarness.CreateTree();
        using var api = MultiplayerApi.Attach(tree);
        var (server, client) = LoopbackTransport.CreatePair();
        Assert.Throws<ArgumentException>(() => api.StartServer(client));
        Assert.Throws<ArgumentException>(() => api.StartClient(server));
        api.StartServer(server);
        Assert.Throws<InvalidOperationException>(() => api.StartServer(LoopbackTransport.CreateServer()));
        Assert.Throws<InvalidOperationException>(() => api.RegisterScene(NetHarness.TankScene, "scn_000000000001"));
        Assert.Throws<ArgumentException>(() => new MultiplayerApi(tree, api.Messages)); // frozen registry
        api.Stop();
        api.Stop();
        client.Dispose();
        tree.Shutdown();
    }
}
