using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>#448: clients that only have what is near them (docs/networking/replication-of-entities.md#only-what-is-near).</summary>
public sealed class InterestTests
{
    private const float Cell = 50f;

    private static NetHarness Harness(NetworkConditions? conditions = null) => NetHarness.WithTanks(conditions, configure: static api => api.InterestCellSize = Cell);

    private static Entity Copy(NetHarness net, NetHarness.Client client, Entity entity) => net.Copy(client, entity);

    private static void Move(NetHarness net, Entity entity, float x, float z = 0f) => net.ServerTree.World.Get<LocalTransform>(entity).Translation = new Vector3(x, 0f, z);

    [Fact]
    public void InterestByCellBoundsSnapshots()
    {
        // The goal of #448: 10,000 entities on 5 km by 5 km, all of which change every tick, and a client in one cell.
        using var net = Harness();
        var world = net.ServerTree.World;
        var all = new List<Entity>();
        for (var i = 0; i < 10_000; i++)
            all.Add(world.Spawn(new LocalTransform(new Vector3(i % 100 * 50f, 0f, i / 100 * 50f)), new Networked(), new NetHealth()));
        var client = net.Join();
        net.Step(5);
        Assert.Equal(0, client.Api.Stats.NetworkedEntities); // nothing is its own yet, so it sees nothing
        var player = net.SpawnTank(2510f, client.Api.LocalPeerId);
        Move(net, player, 2510f, 2510f);
        net.Step(10);

        Assert.Equal(9 + 2, client.Api.Stats.NetworkedEntities);
        foreach (var chunk in client.Tree.World.Query<Networked, LocalTransform>())
        {
            if (chunk.Has<Parent>())
                continue; // the turret, which counts from its hull
            foreach (var place in chunk.ReadColumn<LocalTransform>())
                Assert.True(Vector3.Distance(place.Translation, new Vector3(2510f, 0f, 2510f)) < 2.3f * Cell);
        }

        var most = 0L;
        for (var tick = 0; tick < 120; tick++)
        {
            for (var i = 0; i < all.Count; i++)
            {
                world.Get<LocalTransform>(all[i]).Translation.Y += 0.01f;
                world.Get<NetHealth>(all[i]).Points++;
            }

            net.Step();
            Assert.True(net.Server.GetPeerStats(client.Api.LocalPeerId, out var stats));
            most = Math.Max(most, stats.LastSnapshotBytes);
        }

        Assert.InRange(most, 100, 1200);
        net.Step(20);
        Assert.Equal(world.Read<NetHealth>(all[(50 * 100) + 50]).Points, client.Tree.World.Read<NetHealth>(Copy(net, client, all[(50 * 100) + 50])).Points);
    }

    [Fact]
    public void WhatGoesOutOfSightComesBackAsItIsThen()
    {
        using var net = Harness();
        var (client, other) = (net.Join(), net.Join());
        net.SpawnTank(10f, client.Api.LocalPeerId);
        var tank = net.SpawnTank(70f);
        net.Step(5);
        var copy = Copy(net, client, tank);
        Assert.False(copy.IsNull);
        Assert.True(net.Server.IsSeenBy(client.Api.LocalPeerId, tank));
        Assert.False(net.Server.IsSeenBy(other.Api.LocalPeerId, tank));
        Assert.True(Copy(net, other, tank).IsNull);

        using var gone = client.Tree.World.ReadEvents<NetworkDespawned>();
        Move(net, tank, 300f);
        net.Step(5);
        var id = net.ServerTree.World.Read<Networked>(tank).Id;
        Assert.Equal(new NetworkDespawned(id, IsOutOfSight: true), Assert.Single(gone.Read().ToArray()));
        Assert.False(client.Tree.World.IsAlive(copy));
        Assert.Equal(2, client.Api.Stats.NetworkedEntities);

        net.ServerTree.World.Get<NetHealth>(tank).Points = 7;
        net.Step(5);
        Move(net, tank, 60f);
        net.Step(5);
        copy = Copy(net, client, tank);
        Assert.Equal((7, 60f), (client.Tree.World.Read<NetHealth>(copy).Points, client.Tree.World.Read<LocalTransform>(copy).Translation.X));
        Assert.Equal(4, client.Api.Stats.NetworkedEntities); // with its turret

        net.ServerTree.World.Get<NetHealth>(tank).Points = 6;
        net.Step(5);
        Assert.Equal(6, client.Tree.World.Read<NetHealth>(copy).Points);
        net.ServerTree.World.Hierarchy.Despawn(tank);
        net.Step(5);
        Assert.Equal(new NetworkDespawned(id), Assert.Single(gone.Read().ToArray()));
        Assert.Equal(2, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void AClientSeesFromAllThatIsItsOwn()
    {
        using var net = Harness();
        var client = net.Join();
        var (first, second) = (net.SpawnTank(0f), net.SpawnTank(1000f));
        var scout = net.SpawnTank(10f, client.Api.LocalPeerId);
        net.Step(5);
        Assert.Equal((false, true), (Copy(net, client, first).IsNull, Copy(net, client, second).IsNull));
        Move(net, scout, 1010f);
        net.Step(5);
        Assert.Equal((true, false), (Copy(net, client, first).IsNull, Copy(net, client, second).IsNull));
        net.ServerTree.World.Get<Networked>(first).Authority = client.Api.LocalPeerId;
        net.Step(5);
        Assert.Equal((false, false), (Copy(net, client, first).IsNull, Copy(net, client, second).IsNull));
        net.ServerTree.World.Hierarchy.Despawn(scout);
        net.Step(5);
        Assert.Equal((false, true), (Copy(net, client, first).IsNull, Copy(net, client, second).IsNull));
    }

    [Fact]
    public void StandingOnABorderChangesNothing()
    {
        using var net = Harness();
        var client = net.Join();
        net.SpawnTank(10f, client.Api.LocalPeerId);
        var tank = net.SpawnTank(99f);
        net.Step(5);
        using var gone = client.Tree.World.ReadEvents<NetworkDespawned>();
        for (var i = 0; i < 60; i++)
        {
            Move(net, tank, i % 8 < 4 ? 99f : 103f);
            net.Step();
        }

        Assert.Empty(gone.Read().ToArray());
    }

    [Fact]
    public void SomeThingsAreSeenEverywhere()
    {
        using var net = Harness();
        var client = net.Join();
        var world = net.ServerTree.World;
        var score = world.Spawn(new Networked(), new NetHealth { Points = 3 });
        var tower = world.Spawn(new LocalTransform(new Vector3(5000f, 0f, 0f)), new Networked { Everywhere = true }, new NetHealth());
        net.Step(5);
        Assert.Equal(3, client.Tree.World.Read<NetHealth>(Copy(net, client, score)).Points);
        Assert.False(Copy(net, client, tower).IsNull);
        world.Get<Networked>(tower).Everywhere = false;
        net.Step(5);
        Assert.True(Copy(net, client, tower).IsNull);
    }

    [Fact]
    public void WhatIsAttachedGoesWithIt()
    {
        using var net = Harness();
        var client = net.Join();
        var world = net.ServerTree.World;
        net.SpawnTank(0f, client.Api.LocalPeerId);
        var truck = net.SpawnTank(20f);
        net.Step(5);
        var trailer = world.Spawn(new LocalTransform(new Vector3(0f, 0f, 400f)), new Networked(), new Parent(truck), new NetHealth());
        net.Step(5);
        Assert.Equal(Copy(net, client, truck), client.Tree.World.Read<Parent>(Copy(net, client, trailer)).Value);
        Move(net, truck, 500f);
        net.Step(5);
        Assert.True(Copy(net, client, trailer).IsNull);
        Move(net, truck, 20f);
        net.Step(5);
        Assert.Equal(Copy(net, client, truck), client.Tree.World.Read<Parent>(Copy(net, client, trailer)).Value);
        Assert.Equal(5, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void WhatIsOfTheLevelStaysAsItWasLastSeen()
    {
        using var content = new World();
        var door = content.Spawn(new LocalTransform(new Vector3(500f, 0f, 0f)), new Networked(), new NetHealth());
        var level = EntityScene.FromWorld(content, new Dictionary<string, Entity> { ["door"] = door });
        using var net = Harness();
        var client = net.Join();
        net.ServerTree.ChangeScene(level);
        client.Tree.ChangeScene(EntityScene.Parse(level.ToJson()));
        var here = client.Tree.World.Resource<SceneEntities>()["door"];
        var there = net.ServerTree.World.Resource<SceneEntities>()["door"];
        var player = net.SpawnTank(0f, client.Api.LocalPeerId);
        net.Step(5);
        net.ServerTree.World.Get<NetHealth>(there).Points = 5;
        net.Step(5);
        Assert.Equal(100, client.Tree.World.Read<NetHealth>(here).Points);
        Assert.False(net.Server.IsSeenBy(client.Api.LocalPeerId, there));
        Move(net, player, 480f);
        net.Step(5);
        Assert.Equal(5, client.Tree.World.Read<NetHealth>(here).Points);
        Move(net, player, 0f);
        net.Step(5);
        Assert.True(client.Tree.World.IsAlive(here));
        net.ServerTree.World.Hierarchy.Despawn(there);
        net.Step(5);
        Assert.False(client.Tree.World.IsAlive(here));
    }

    [Fact]
    public void ALossyNetworkEndsWithTheSame()
    {
        using var net = Harness(new NetworkConditions { Latency = 0.04, Jitter = 0.03, Loss = 0.15 });
        var client = net.Join();
        var world = net.ServerTree.World;
        var player = net.SpawnTank(0f, client.Api.LocalPeerId);
        var random = new Random(5);
        var tanks = Enumerable.Range(0, 40).Select(i => net.SpawnTank(i * 10f)).ToList();
        for (var i = 0; i < 900; i++)
        {
            foreach (var tank in tanks)
            {
                ref var place = ref world.Get<LocalTransform>(tank);
                place.Translation.X = Math.Clamp(place.Translation.X + ((random.NextSingle() - 0.5f) * 40f), 0f, 400f);
                if (random.Next(20) == 0)
                    world.Get<NetHealth>(tank).Points = random.Next(1000);
            }

            Move(net, player, 200f + (200f * MathF.Sin(i / 60f)));
            if (i % 30 == 0)
            {
                world.Hierarchy.Despawn(tanks[0]);
                tanks.RemoveAt(0);
                tanks.Add(net.SpawnTank(random.Next(400)));
            }

            net.Step();
        }

        net.Step(120);
        var seen = 0;
        foreach (var tank in tanks)
        {
            var copy = Copy(net, client, tank);
            Assert.Equal(net.Server.IsSeenBy(client.Api.LocalPeerId, tank), !copy.IsNull);
            if (copy.IsNull)
                continue;
            seen++;
            Assert.Equal(world.Read<NetHealth>(tank).Points, client.Tree.World.Read<NetHealth>(copy).Points);
            Assert.Equal(world.Read<LocalTransform>(tank).Translation.X, client.Tree.World.Read<LocalTransform>(copy).Translation.X, 1e-3f);
        }

        Assert.InRange(seen, 1, 39);
        Assert.Equal((seen + 1) * 2, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void TheSizeIsSetBeforeTheStart()
    {
        using var net = NetHarness.WithTanks();
        Assert.Throws<InvalidOperationException>(() => net.Server.InterestCellSize = 5f);
        Assert.Throws<ArgumentOutOfRangeException>(() => net.Server.InterestCellSize = -1f);
    }

    [Fact]
    public void ANetworkTickAllocatesNothing()
    {
        using var net = Harness();
        var client = net.Join();
        var world = net.ServerTree.World;
        var player = net.SpawnTank(0f, client.Api.LocalPeerId);
        var tanks = Enumerable.Range(0, 400).Select(i => net.SpawnTank(i * 10f)).ToArray();
        var tick = 0;
        void Step()
        {
            // The tanks far away change their cells all the time, those near only move in theirs.
            for (var i = 0; i < tanks.Length; i++)
                world.Get<LocalTransform>(tanks[i]).Translation.X = i * 10f + (i >= 50 ? tick % 10 * 30f : tick % 10 * 0.1f);
            Move(net, player, tick++ % 7);
            net.Step(4);
        }

        for (var i = 0; i < 40; i++)
            Step();
        Assert.InRange(client.Api.Stats.NetworkedEntities, 20, 60);
        Assert.Equal(0, AllocationGate.SmallestWindow(Step));
    }
}
