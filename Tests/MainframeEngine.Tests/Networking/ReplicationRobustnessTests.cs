using System.Diagnostics.CodeAnalysis;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>
/// Clients that misbehave, bad networks, snapshot byte budgets, stalled acknowledgements, connect fallback and API misuse
/// (<see cref="EntityConnectionTests"/> has the malformed spawns).
/// </summary>
public sealed class ReplicationRobustnessTests
{
    [Fact]
    public void ASnapshotBudgetSpreadsChangesOverTicksAndStillConverges()
    {
        using var net = NetHarness.WithTanks(configure: api => api.MaxSnapshotBytes = 200);
        var client = net.Join();
        var server = net.ServerTree.World;
        var tanks = Enumerable.Range(0, 40).Select(_ => net.SpawnTank()).ToArray();
        net.Step(3);

        // Every tank changes every frame: far more than 200 bytes per tick.
        var largest = 0;
        for (var frame = 0; frame < 120; frame++)
        {
            foreach (var tank in tanks)
            {
                server.Get<LocalTransform>(tank).Translation.X += 0.01f;
                server.Get<NetHealth>(tank).Points++;
            }

            net.Step();
            largest = Math.Max(largest, net.Server.Stats.LastSnapshotBytes);
        }

        Assert.InRange(largest, 100, 200 + MessageHeader.Size);
        net.Step(120); // changes stop: the rest goes out over the next ticks
        AssertSame(net, client, tanks);

        // Acknowledgements kept progressing (no stall disconnect), and idle snapshots are empty again.
        Assert.True(client.Api.IsConnected);
        Assert.Equal(MessageHeader.Size + 1, net.Server.Stats.LastSnapshotBytes);
    }

    [Theory]
    [InlineData(0.3, 0.0, 0.0, 1, 0)]
    [InlineData(0.2, 0.03, 0.06, 2, 0)]
    [InlineData(0.1, 0.02, 0.05, 3, 0)]
    [InlineData(0.2, 0.03, 0.05, 4, 300)]
    public void EveryoneEndsUpWithTheSameOverABadNetwork(double loss, double latency, double jitter, int seed, int budget)
    {
        var conditions = new NetworkConditions { Loss = loss, Latency = latency, Jitter = jitter, Duplication = 0.1 };
        using var net = NetHarness.WithTanks(conditions, seed, api => api.MaxSnapshotBytes = budget);
        var a = net.Join();
        var server = net.ServerTree.World;
        var tanks = Enumerable.Range(0, 20).Select(_ => net.SpawnTank()).ToArray();
        var b = net.Join(); // joins mid-way

        var random = new Random(seed);
        for (var frame = 0; frame < 300; frame++)
        {
            var tank = tanks[random.Next(frame > 150 ? 1 : 0, tanks.Length)];
            server.Get<NetHealth>(tank).Points = random.Next(1000);
            server.Get<LocalTransform>(tank).Translation.X += 0.01f;
            if (frame == 150)
                server.Hierarchy.Despawn(tanks[0]); // the message is reliable, whatever is lost
            net.Step();
        }

        net.Step(180); // settle: changes stop, snapshots keep repeating until acknowledged
        foreach (var client in new[] { a, b })
        {
            Assert.Equal(38, client.Api.Stats.NetworkedEntities);
            AssertSame(net, client, tanks[1..]);
        }

        Assert.True(a.Api.Stats.SnapshotsDiscarded + ((SimulatedTransport)net.Server.Bus!.Transport).Dropped > 0);
    }

    private static void AssertSame(NetHarness net, NetHarness.Client client, Entity[] entities)
    {
        var (server, world) = (net.ServerTree.World, client.Tree.World);
        Assert.All(entities, entity =>
        {
            var copy = net.Copy(client, entity);
            Assert.Equal(server.Read<NetHealth>(entity).Points, world.Read<NetHealth>(copy).Points);
            Assert.Equal(server.Read<LocalTransform>(entity).Translation, world.Read<LocalTransform>(copy).Translation);
        });
    }

    [Fact]
    public void AClientThatNeverAcknowledgesNewSnapshotsIsDisconnected()
    {
        using var net = new NetHarness(configure: api => api.PeerTimeout = 1f);
        // A raw client: completes the handshake, then keeps sending a stale acknowledgement (alive, but stuck).
        var registry = new MessageRegistry();
        using var registryOwner = new MultiplayerApi(new SceneTree(), registry);
        var endpoint = (LoopbackTransport)net.Server.Bus!.Transport;
        using var stuck = new MessageBus(endpoint.ConnectClient(registry.Fingerprint), registry);
        var reasons = new List<DisconnectReason>();
        stuck.PeerDisconnected += (_, reason) => reasons.Add(reason);
        var left = new List<DisconnectReason>();
        net.Server.PeerLeft += (_, reason) => left.Add(reason);

        stuck.Poll();
        stuck.Send(LoopbackTransport.RemotePeerId, new HelloMessage { ReplicationFingerprint = net.Server.ReplicationFingerprint });
        for (var frame = 0; frame < 120 && reasons.Count == 0; frame++)
        {
            net.Step();
            stuck.Poll();
            if (reasons.Count == 0)
                stuck.Send(LoopbackTransport.RemotePeerId, new AckMessage { Tick = 1 }, NetChannel.Unreliable);
        }

        Assert.Equal([DisconnectReason.Timeout], reasons);
        net.Step(2); // the server hears about the disconnect on its next poll
        Assert.Equal([DisconnectReason.Timeout], left);
    }

    [Fact]
    public void SnapshotEntriesWithBadLengthsAreMalformed()
    {
        using var net = NetHarness.WithTanks();
        var client = net.Join();
        var tank = net.SpawnTank();
        net.Step(3);
        var dropped = new List<MessageDropReason>();
        client.Api.Bus!.MessageDropped += (_, reason) => dropped.Add(reason);
        using var writer = new NetBufferWriter();
        new MessageHeader(1, ReplicationMessageIds.Snapshot, net.Server.Tick + 100).Write(writer);
        writer.Write((byte)2); // entities follow
        writer.WriteVarUInt32(net.ServerTree.World.Read<Networked>(tank).Id & 0xFFFFFF);
        writer.Write((byte)1);
        writer.WriteVarUInt32(1_000_000); // longer than the packet
        ((ITransportListener)client.Api.Bus).OnReceive(LoopbackTransport.RemotePeerId, NetChannel.Unreliable, writer.WrittenSpan);
        Assert.Equal([MessageDropReason.Malformed], dropped);
    }

    /// <summary>A transport whose connection attempt fails on the first poll (like an unreachable ENet host).</summary>
    private sealed class UnreachableTransport : ITransport
    {
        private bool _reported;

        public bool IsServer => false;

        public void Poll(ITransportListener listener)
        {
            if (_reported)
                return;
            _reported = true;
            listener.OnPeerDisconnected(new PeerId(1), DisconnectReason.ConnectFailed);
        }

        public bool Send(PeerId peer, NetChannel channel, ReadOnlySpan<byte> payload) => false;

        public void Disconnect(PeerId peer, DisconnectReason reason)
        {
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class UnreachableFactory : ITransportFactory
    {
        public int Attempts { get; private set; }

        public string Scheme => "dead";

        public bool TryConnect(in NetworkAddress address, uint connectData, [NotNullWhen(true)] out ITransport? transport, out string? failure)
        {
            Attempts++;
            transport = new UnreachableTransport();
            failure = null;
            return true;
        }
    }

    [Fact]
    public void AFailedConnectionFallsBackToTheNextAddress()
    {
        using var net = new NetHarness();
        var dead = new UnreachableFactory();
        var loopback = new LoopbackTransportFactory();
        var selector = new TransportSelector();
        selector.Register(dead);
        selector.Register(loopback);
        loopback.Add("host", (LoopbackTransport)net.Server.Bus!.Transport);

        var tree = NetHarness.CreateTree();
        var api = net.CreateApi(tree);
        var reasons = new List<DisconnectReason>();
        api.Disconnected += reasons.Add;
        Assert.True(api.TryConnect("dead:a;dead:b;loopback:host", selector));
        var time = new GameTime { DeltaTime = NetHarness.FrameTime };
        for (var frame = 0; frame < 20 && !api.IsConnected; frame++)
        {
            net.ServerTree.Tick(time);
            tree.Tick(time);
        }

        Assert.True(api.IsConnected);
        Assert.Equal(2, dead.Attempts);
        Assert.Empty(reasons); // fallbacks are silent

        // Nothing left to try: one Disconnected with the last reason.
        api.Stop();
        Assert.True(api.TryConnect("dead:a;dead:b", selector));
        for (var frame = 0; frame < 5; frame++)
            tree.Tick(time);
        Assert.Equal([DisconnectReason.ConnectFailed], reasons);
        Assert.Equal(MultiplayerMode.Offline, api.Mode);
        tree.Shutdown();
        tree.Servers.Dispose();
    }

    [Fact]
    public void MisuseIsRejected()
    {
        using var net = new NetHarness();
        var client = net.Join();
        Assert.Throws<InvalidOperationException>(() => net.Server.TickRate = 20);
        net.Server.TickRate = MultiplayerApi.DefaultTickRate; // unchanged: fine
        // A kicked client stops receiving at once (it leaves ConnectedPeers before the disconnect completes).
        net.Server.Kick(client.Api.LocalPeerId);
        Assert.Empty(net.Server.ConnectedPeers.ToArray());
        var snapshots = net.Server.Stats.Snapshots;
        net.Step(4);
        Assert.Equal(snapshots, net.Server.Stats.Snapshots);
    }
}
