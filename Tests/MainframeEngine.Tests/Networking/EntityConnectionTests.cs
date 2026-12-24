using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

internal struct NetDrive : INetworkTransferable
{
    public uint Tank;
    public Vector3 Way;

    public readonly void NetworkWrite(NetBufferWriter writer)
    {
        writer.Write(Tank);
        writer.Write(in Way);
    }

    public void NetworkRead(NetBufferReader reader)
    {
        Tank = reader.ReadUInt32();
        NetCodec.Read(reader, out Way);
    }
}

/// <summary>The systems of a game with <see cref="NetDrive"/>.</summary>
internal static partial class NetDriveSystems
{
    /// <summary>The server's: a player moves their own tank.</summary>
    [System]
    public static void Drive(Res<MultiplayerApi> net, EventReader<Received<NetDrive>> drives, LookupMut<LocalTransform> places)
    {
        foreach (var (sender, drive) in drives)
        {
            if (net.Value.IsServer && net.Value.FindEntity(drive.Tank, sender) is { IsNull: false } tank)
                places[tank].Translation += drive.Way;
        }
    }
}

/// <summary>Replicated entities when peers come, go, fail and misbehave, and the messages they send each other (docs/networking/replication-of-entities.md).</summary>
public sealed class EntityConnectionTests
{
    private static NetHarness Harness(NetworkConditions? conditions = null, Action<MultiplayerApi>? configure = null) => NetHarness.WithTanks(conditions, configure: api =>
    {
        api.RegisterMessage<NetDrive>();
        configure?.Invoke(api);
    });

    private static Entity Spawn(NetHarness net, float x = 0, PeerId authority = default) => net.SpawnTank(x, authority);

    private static Entity Copy(NetHarness net, NetHarness.Client client, Entity entity) => net.Copy(client, entity);

    private static Vector3 Place(SceneTree tree, Entity entity) => tree.World.Read<LocalTransform>(entity).Translation;

    [Fact]
    public void WhatGoesInTheFrameItCameIsNeverSent()
    {
        using var net = Harness();
        var client = net.Join();
        using var arrived = client.Tree.World.ReadEvents<NetworkSpawned>();
        net.ServerTree.World.Hierarchy.Update();
        net.ServerTree.World.Hierarchy.Despawn(Spawn(net));
        net.Step(5);
        Assert.Empty(arrived.Read().ToArray());
        Assert.Equal(0, net.Server.Stats.NetworkedEntities);
    }

    [Fact]
    public void AClientMayDespawnItsOwnCopy()
    {
        using var net = Harness();
        var client = net.Join();
        var (a, b) = (Spawn(net), Spawn(net));
        net.Step(3);
        client.Tree.World.Hierarchy.Update();
        client.Tree.World.Hierarchy.Despawn(Copy(net, client, a));
        net.Step(2);
        Assert.True(Copy(net, client, a).IsNull);

        var server = net.ServerTree.World;
        for (var frame = 0; frame < 10; frame++)
        {
            server.Get<LocalTransform>(a).Translation.X++;
            server.Get<NetHealth>(a).Points = frame;
            server.Get<NetHealth>(b).Points = frame;
            net.Step();
        }

        net.Step(5);
        Assert.Equal(9, client.Tree.World.Read<NetHealth>(Copy(net, client, b)).Points);
        Assert.True(net.Server.GetPeerStats(client.Api.LocalPeerId, out var stats));
        Assert.InRange((int)(net.Server.Tick - stats.AckedTick), 0, 2); // it goes on acknowledging
        server.Hierarchy.Despawn(a);
        net.Step(3);
        Assert.Equal(2, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void AuthorityFollowsWhoeverItIsGivenTo()
    {
        using var net = Harness();
        var (owner, other) = (net.Join(), net.Join());
        var tank = Spawn(net, authority: owner.Api.LocalPeerId);
        net.Step(3);
        Assert.False(owner.Api.FindEntity(net.ServerTree.World.Read<Networked>(tank).Id, owner.Api.LocalPeerId).IsNull);
        Assert.Equal(owner.Api.LocalPeerId, other.Tree.World.Read<Networked>(Copy(net, other, tank)).Authority);

        net.ServerTree.World.Get<Networked>(tank).Authority = other.Api.LocalPeerId;
        net.Step(3);
        Assert.Equal(other.Api.LocalPeerId, owner.Tree.World.Read<Networked>(Copy(net, owner, tank)).Authority);
        Assert.True(owner.Api.FindEntity(net.ServerTree.World.Read<Networked>(tank).Id, owner.Api.LocalPeerId).IsNull);
        Assert.Throws<ArgumentException>(() => Spawn(net, authority: new PeerId(4242)));
        Assert.Throws<InvalidOperationException>(() => owner.Api.Spawn(NetHarness.TankScene, LocalTransform.Identity));
    }

    [Fact]
    public void WhatWasSpawnedForAClientThatLeavesAtOnceGoesToo()
    {
        using var net = Harness(configure: api => api.TickRate = 5); // twelve frames to a tick
        var client = net.Join();
        var before = net.ServerTree.World.EntityCount;
        var tank = Spawn(net, authority: client.Api.LocalPeerId);
        client.Api.Stop();
        net.Step(2);
        Assert.Empty(net.Server.ConnectedPeers.ToArray());
        Assert.False(net.ServerTree.World.IsAlive(tank));
        Assert.Equal(before, net.ServerTree.World.EntityCount);
    }

    [Fact]
    public void AClientMayJoinBetweenADespawnAndTheTickThatTells()
    {
        using var net = Harness(configure: api => api.TickRate = 5);
        var (gone, kept) = (Spawn(net), Spawn(net));
        net.Step(15);
        for (var frame = 0; frame < 12; frame++) // whatever frame the hello comes in
        {
            var client = net.AddClient();
            var next = Spawn(net);
            net.ServerTree.World.Hierarchy.Update();
            net.ServerTree.World.Hierarchy.Despawn(gone);
            gone = next;
            net.Step(26 + frame);
            Assert.True(client.Api.IsConnected);
            Assert.Equal(net.Server.Stats.NetworkedEntities, client.Api.Stats.NetworkedEntities);
            Assert.False(Copy(net, client, kept).IsNull);
        }
    }

    [Fact]
    public void AServerThatStopsKeepsItsEntitiesAndCanStartAgain()
    {
        using var net = Harness();
        var client = net.Join();
        var reasons = new List<DisconnectReason>();
        client.Api.Disconnected += reasons.Add;
        var tank = Spawn(net, 3);
        net.Step(3);
        using var gone = client.Tree.World.ReadEvents<NetworkDespawned>();

        net.Server.Stop();
        Assert.True(net.ServerTree.World.IsAlive(tank));
        Assert.Equal(0u, net.ServerTree.World.Read<Networked>(tank).Id);
        net.Step(2);
        Assert.Equal([DisconnectReason.Shutdown], reasons);
        Assert.Single(gone.Read().ToArray());
        Assert.Equal(0, client.Tree.World.Query<Networked>().EntityCount);

        var endpoint = LoopbackTransport.CreateServer();
        net.Server.StartServer(endpoint);
        client.Api.StartClient(endpoint.ConnectClient(client.Api.Messages.Fingerprint));
        net.StepUntil(() => client.Api.Stats.NetworkedEntities == 2);
        Assert.Equal(new Vector3(3, 0, 0), Place(client.Tree, Copy(net, client, tank)));
    }

    [Fact]
    public void AClientThatHearsNothingAnyMoreDropsWhatItHad()
    {
        using var net = Harness(NetworkConditions.None, api => api.PeerTimeout = 1);
        var client = net.Join();
        var reasons = new List<DisconnectReason>();
        client.Api.Disconnected += reasons.Add;
        Spawn(net);
        net.Step(3);
        Assert.Equal(2, client.Tree.World.Query<Networked>().EntityCount);
        ((SimulatedTransport)net.Server.Bus!.Transport).Conditions = new NetworkConditions { Loss = 1 };
        net.Step(90);
        Assert.Equal([DisconnectReason.Timeout], reasons);
        Assert.Equal(0, client.Tree.World.Query<Networked>().EntityCount);
    }

    [Fact]
    public void MotionGoesOnForAWhileWhenSnapshotsStop()
    {
        using var net = Harness(NetworkConditions.None);
        var client = net.Join();
        var tank = Spawn(net);
        void Drive(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                net.ServerTree.World.Get<LocalTransform>(tank).Translation.X += 0.05f;
                net.Step();
            }
        }

        net.Step(3);
        Drive(60);
        var copy = Copy(net, client, tank);
        var known = Place(net.ServerTree, tank).X;
        Assert.InRange(known - Place(client.Tree, copy).X, 0.2f, 0.45f); // a tenth of a second and the way
        ((SimulatedTransport)net.Server.Bus!.Transport).Conditions = new NetworkConditions { Loss = 1 };
        Drive(60);
        var stopped = Place(client.Tree, copy).X;
        Assert.InRange(stopped, known + 0.6f, known + 0.85f); // a quarter of a second at 3 a second
        Drive(30);
        Assert.Equal(stopped, Place(client.Tree, copy).X);
    }

    [Fact]
    public void WithoutBlendingEverythingIsThereAtOnce()
    {
        using var net = Harness();
        var client = net.Join();
        var tank = Spawn(net);
        net.Step(30);
        var copy = Copy(net, client, tank);
        net.ServerTree.World.Get<LocalTransform>(tank).Translation.X = 1;
        net.Step(3);
        Assert.InRange(Place(client.Tree, copy).X, 0, 0.99f);
        client.Api.Interpolation = false; // what is on its way as well
        Assert.Equal(1, Place(client.Tree, copy).X);
        net.ServerTree.World.Get<LocalTransform>(tank).Translation.X = 2;
        net.Step(3);
        Assert.Equal(2, Place(client.Tree, copy).X);
    }

    [Fact]
    public void ABrokenSpawnLeavesNothingBehind()
    {
        using var net = Harness();
        var client = net.Join();
        var tank = Spawn(net);
        net.Step(3);
        var world = client.Tree.World;
        var before = world.EntityCount;
        var dropped = new List<MessageDropReason>();
        client.Api.Bus!.MessageDropped += (_, reason) => dropped.Add(reason);

        void Receive(PeerId sender, ushort message, Action<NetBufferWriter> write)
        {
            using var writer = new NetBufferWriter();
            new MessageHeader(1, message, net.Server.Tick + 1).Write(writer);
            write(writer);
            ((ITransportListener)client.Api.Bus!).OnReceive(sender, NetChannel.Reliable, writer.WrittenSpan);
        }

        // A server's own entity, and with it something that cannot be, if any.
        var itself = (uint)ReplicationRegistry.Components.ToList().FindIndex(it => it.Name == typeof(Networked).FullName);
        void Entry(NetBufferWriter writer, uint slot, uint? other = null)
        {
            writer.WriteVarUInt32(slot);
            writer.Write((byte)1);
            writer.WriteVarUInt32(other is null ? 3u : 5);
            writer.WriteVarUInt32(itself);
            writer.WriteVarUInt64(1);
            writer.WriteVarUInt64(MultiplayerApi.ServerPeerId);
            if (other is null)
                return;
            writer.WriteVarUInt32(other.Value);
            writer.WriteVarUInt64(0);
        }

        void Header(NetBufferWriter writer, byte kind)
        {
            writer.Write(kind);
            if (kind == 1)
                writer.WriteVarUInt32(0); // the tank
            writer.Write((byte)0); // no parent
        }

        var used = net.ServerTree.World.Read<Networked>(tank).Id & 0xFFFFFF;
        Action<NetBufferWriter>[] broken =
        [
            writer => { Header(writer, 1); Entry(writer, used); }, // in use
            writer => { Header(writer, 1); Entry(writer, 0); }, // no such slot
            writer => { Header(writer, 1); Entry(writer, 50, 100); }, // no such component
            writer => { Header(writer, 1); Entry(writer, 50); writer.Write(true); Entry(writer, 51, 100); }, // in its second part
            writer => { Header(writer, 4); Entry(writer, 50, 100); },
            writer => { Header(writer, 4); Entry(writer, 50, itself); }, // takes away what makes it one
            writer => { Header(writer, 4); writer.WriteVarUInt32(50); writer.Write((byte)1); writer.Write((byte)0); }, // never says that it is one
            writer => writer.Write((byte)9), // no such kind
            writer => { writer.Write((byte)1); writer.WriteVarUInt32(77); writer.Write((byte)0); }, // no such scene
        ];
        foreach (var write in broken)
            Receive(LoopbackTransport.RemotePeerId, ReplicationMessageIds.EntitySpawns, write);
        Assert.Equal(broken.Length, dropped.Count);
        Assert.All(dropped, reason => Assert.Equal(MessageDropReason.Malformed, reason));
        Receive(LoopbackTransport.RemotePeerId, ReplicationMessageIds.EntitySpawns, writer => { Header(writer, 4); Entry(writer, 50); writer.Write((byte)0); });
        Assert.Equal(broken.Length, dropped.Count); // the slot is still free
        Assert.Equal(before + 1, world.EntityCount);
        Assert.Equal(3, client.Api.Stats.NetworkedEntities);

        // Nobody but the server is believed.
        Receive(new PeerId(77), ReplicationMessageIds.EntityDespawns, writer =>
        {
            writer.WriteVarUInt32(1);
            writer.WriteVarUInt32(used);
            writer.Write((byte)1);
        });
        net.ServerTree.World.Get<NetHealth>(tank).Points = 3;
        net.Step(3);
        Assert.Equal(3, world.Read<NetHealth>(Copy(net, client, tank)).Points);
    }

    [Fact]
    public void APlayerMovesTheirOwnTankByMessages()
    {
        using var net = Harness();
        var (owner, other) = (net.Join(), net.Join());
        NetDriveSystems.AddSystems(net.ServerTree.Schedules);
        NetDriveSystems.AddSystems(owner.Tree.Schedules);
        using var heard = net.ServerTree.World.ReadEvents<Received<NetDrive>>();
        var (tank, hosts) = (Spawn(net, authority: owner.Api.LocalPeerId), Spawn(net));
        net.Step(3);
        var drive = new NetDrive { Tank = net.ServerTree.World.Read<Networked>(tank).Id, Way = Vector3.UnitX };
        Assert.True(owner.Api.SendToServer(in drive));
        Assert.True(other.Api.SendToServer(in drive, NetChannel.Unreliable)); // not theirs
        Assert.True(net.Server.SendToServer(in drive)); // nor the host's
        Assert.True(net.Server.SendToServer(drive with { Tank = net.ServerTree.World.Read<Networked>(hosts).Id }));
        net.Step(30);

        Assert.Equal(4, heard.Read().Length);
        Assert.Equal(Vector3.UnitX, Place(net.ServerTree, tank));
        Assert.Equal(Vector3.UnitX, Place(net.ServerTree, hosts));
        Assert.Equal(Vector3.UnitX, Place(other.Tree, Copy(net, other, tank)));
    }

    [Fact]
    public void MessagesReachWhoTheyAreFor()
    {
        using var net = Harness();
        var (a, b) = (net.Join(), net.Join());
        using var host = net.ServerTree.World.ReadEvents<Received<NetDrive>>();
        using var first = a.Tree.World.ReadEvents<Received<NetDrive>>();
        using var second = b.Tree.World.ReadEvents<Received<NetDrive>>();

        net.Server.SendToClients(new NetDrive { Tank = 1 });
        Assert.True(net.Server.SendToClient(b.Api.LocalPeerId, new NetDrive { Tank = 2 }));
        Assert.True(net.Server.SendToClient(MultiplayerApi.ServerPeerId, new NetDrive { Tank = 3 }));
        Assert.False(net.Server.SendToClient(new PeerId(4242), new NetDrive { Tank = 4 }));
        Assert.Empty(host.Read().ToArray()); // not before the next frame
        net.Step(2);
        Assert.Equal([1u, 3], Tanks(host));
        Assert.Equal([1u], Tanks(first));
        Assert.Equal([1u, 2], Tanks(second));
        Assert.Throws<InvalidOperationException>(() => a.Api.SendToClients(new NetDrive()));

        // Not of one who has not joined, nor of one who was thrown out.
        var early = net.AddClient();
        Assert.False(early.Api.SendToServer(new NetDrive()));
        net.StepUntil(() => early.Api.IsConnected);
        early.Api.SendToServer(new NetDrive { Tank = 9 });
        net.Server.Kick(early.Api.LocalPeerId);
        net.Step(2);
        Assert.Empty(Tanks(host));

        static uint[] Tanks(EventCursor<Received<NetDrive>> cursor)
        {
            var received = cursor.Read().ToArray();
            Assert.All(received, it => Assert.Equal(MultiplayerApi.ServerPeerId, it.Sender));
            return [.. received.Select(it => it.Message.Tank)];
        }
    }

    [Fact]
    public void TheSameGameRunsOffline()
    {
        var tree = NetHarness.CreateTree();
        var api = MultiplayerApi.Attach(tree);
        api.RegisterMessage<NetDrive>();
        using var heard = tree.World.ReadEvents<Received<NetDrive>>();
        Assert.True(api.SendToServer(new NetDrive { Tank = 5 }));
        api.SendToClients(new NetDrive { Tank = 6 });
        tree.Tick(new GameTime { DeltaTime = NetHarness.FrameTime });
        Assert.Equal([5u, 6], heard.Read().ToArray().Select(it => it.Message.Tank));
        tree.Shutdown();
    }

    /// <summary>One that systems do not read, but code that subscribes to the bus.</summary>
    private struct NetHail : INetworkTransferable
    {
        public int Value;

        public readonly void NetworkWrite(NetBufferWriter writer) => writer.Write(Value);

        public void NetworkRead(NetBufferReader reader) => Value = reader.ReadInt32();
    }

    [Fact]
    public void AMessageMayGoToTheBusInstead()
    {
        using var net = Harness(configure: api => api.Messages.Register<NetHail>());
        var got = 0;
        net.Server.Bus!.Subscribe((in MessageContext _, in NetHail hail) => got = hail.Value);
        var client = net.Join();
        Assert.False(net.Server.SendToServer(new NetHail { Value = 1 })); // only clients send those to the server
        Assert.True(client.Api.SendToServer(new NetHail { Value = 9 }));
        net.StepUntil(() => got == 9);
    }

    [Fact]
    public void MessagesAllocateNothing()
    {
        using var net = Harness();
        var client = net.Join();
        NetDriveSystems.AddSystems(net.ServerTree.Schedules);
        var tank = Spawn(net, authority: client.Api.LocalPeerId);
        net.Step(3);
        var drive = new NetDrive { Tank = net.ServerTree.World.Read<Networked>(tank).Id, Way = Vector3.UnitX };
        void Drive()
        {
            for (var frame = 0; frame < 4; frame++)
            {
                client.Api.SendToServer(in drive);
                net.Server.SendToServer(in drive);
                net.Server.SendToClients(in drive);
                net.Step();
            }
        }

        for (var i = 0; i < 40; i++)
            Drive();
        Assert.Equal(0, AllocationGate.SmallestWindow(Drive));
        Assert.True(Place(net.ServerTree, tank).X > 100);
    }
}
