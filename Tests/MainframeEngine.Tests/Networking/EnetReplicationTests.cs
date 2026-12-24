using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>
/// Replication over real ENet on UDP loopback: a server and two clients in this process, each with its own scene tree,
/// ticked on wall-clock time. Skipped only when the ENet native is not shipped for this OS.
/// </summary>
[Collection(nameof(SerialEnet))]
public sealed class EnetReplicationTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private sealed class Peer : IDisposable
    {
        public readonly SceneTree Tree = NetHarness.CreateTree();
        public readonly MultiplayerApi Api;

        public readonly List<DisconnectReason> Reasons = [];

        public Peer()
        {
            Api = MultiplayerApi.Attach(Tree);
            Api.Disconnected += Reasons.Add;
            Api.RegisterScene(NetHarness.TankScene, NetHarness.TankUid);
            Api.RegisterMessage<NetDrive>();
            NetDriveSystems.AddSystems(Tree.Schedules);
        }

        public World World => Tree.World;

        public void Dispose()
        {
            Api.Stop();
            Tree.Shutdown();
            Tree.Servers.Dispose();
        }
    }

    private static void Pump(Func<bool> condition, params Peer[] peers)
    {
        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed;
        while (!condition())
        {
            if (clock.Elapsed > Deadline)
                Assert.Fail($"Condition not met within {Deadline.TotalSeconds} s: " + string.Join(" | ", peers.Select(p =>
                    $"{p.Api.Mode} connected={p.Api.IsConnected} id={p.Api.LocalPeerId} peers={p.Api.ConnectedPeers.Length} entities={p.Api.Stats.NetworkedEntities} reasons={string.Join(',', p.Reasons)} rx={p.Api.Stats.BytesReceived} tx={p.Api.Stats.BytesSent}")));
            var now = clock.Elapsed;
            var time = new GameTime { DeltaTime = (float)(now - last).TotalSeconds };
            last = now;
            foreach (var peer in peers)
                peer.Tree.Tick(time);
            Thread.Sleep(2);
        }
    }

    [Fact]
    public void AServerAndTwoClientsReplicateOverEnet()
    {
        EnetTransportTests.SkipUnlessNativePresent();
        var port = EnetTransportTests.FreeUdpPort();
        using var server = new Peer();
        using var a = new Peer();
        using var b = new Peer();
        server.Api.Host(port, maxClients: 4);
        a.Api.Connect("127.0.0.1", port);
        b.Api.Connect("127.0.0.1", port);
        Pump(() => a.Api.IsConnected && b.Api.IsConnected && server.Api.ConnectedPeers.Length == 2, server, a, b);
        Assert.NotEqual(a.Api.LocalPeerId, b.Api.LocalPeerId);

        // Spawned, one of them for client A.
        var mine = server.Api.Spawn(NetHarness.TankScene, LocalTransform.Identity, a.Api.LocalPeerId);
        var shared = server.Api.Spawn(NetHarness.TankScene, LocalTransform.Identity);
        Pump(() => a.Api.Stats.NetworkedEntities == 4 && b.Api.Stats.NetworkedEntities == 4, server, a, b);
        var (mineId, sharedId) = (server.World.Read<Networked>(mine).Id, server.World.Read<Networked>(shared).Id);
        Assert.False(a.Api.FindEntity(mineId, a.Api.LocalPeerId).IsNull);
        Assert.True(b.Api.FindEntity(mineId, b.Api.LocalPeerId).IsNull);

        // A drives its own; B may not. Both see it move.
        var way = new Vector3(0, 0, 2);
        Assert.True(b.Api.SendToServer(new NetDrive { Tank = mineId, Way = new Vector3(9) }));
        Assert.True(a.Api.SendToServer(new NetDrive { Tank = mineId, Way = way }));
        Pump(() => Place(a, mineId) == way && Place(b, mineId) == way, server, a, b);
        Assert.Equal(way, server.World.Read<LocalTransform>(mine).Translation);

        // The server tells everyone, and changes something.
        using var heardByA = a.World.ReadEvents<Received<NetDrive>>();
        using var heardByB = b.World.ReadEvents<Received<NetDrive>>();
        var (toA, toB) = (0, 0);
        server.Api.SendToClients(new NetDrive { Tank = sharedId });
        server.World.Get<NetHealth>(shared).Points = 7;
        Pump(() => (toA += heardByA.Read().Length) == 1 && (toB += heardByB.Read().Length) == 1
            && b.World.Read<NetHealth>(b.Api.FindEntity(sharedId)).Points == 7, server, a, b);

        // A leaves: its tank goes on B, which keeps the other.
        var left = new List<DisconnectReason>();
        server.Api.PeerLeft += (_, reason) => left.Add(reason);
        a.Api.Stop();
        Pump(() => left.Count == 1 && b.Api.FindEntity(mineId).IsNull, server, b);
        Assert.False(b.Api.FindEntity(sharedId).IsNull);
        Assert.True(server.Api.Stats.BytesSent > 0);
        Assert.True(b.Api.Stats.Snapshots > 0);

        // The server shuts down: B is told and cleans up.
        server.Api.Stop();
        Pump(() => b.Reasons.Count == 1, b);
        Assert.Equal(DisconnectReason.Shutdown, b.Reasons[0]);
        Assert.Equal(0, b.World.Query<Networked>().EntityCount);
    }

    private static Vector3 Place(Peer peer, uint id) => peer.World.Read<LocalTransform>(peer.Api.FindEntity(id)).Translation;
}
