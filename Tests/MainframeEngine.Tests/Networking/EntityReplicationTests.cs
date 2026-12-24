using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

[Component]
[Replicated]
internal struct NetHealth
{
    public int Points = 100;
    public float Shield;

    public NetHealth()
    {
    }
}

internal enum NetTeam : byte
{
    None,
    Red,
    Blue,
}

[Component]
internal struct NetAim
{
    [Replicated(Interpolate = true)] public float Angle;
    [Replicated] public NetTeam Team;
    public int Shots; // of this peer alone
}

[Replicated]
internal struct NetStunned : ITag;

/// <summary>Entities with a <see cref="Networked"/> on a server and its clients (docs/networking/replication-of-entities.md).</summary>
public sealed class EntityReplicationTests
{
    private const string TankUid = "scn_00000000e001";

    private static readonly EntityScene s_tank = Tank();

    /// <summary>A hull with a turret that turns by itself, and a lamp that does not.</summary>
    private static EntityScene Tank()
    {
        using var world = new World();
        var hull = world.Spawn(LocalTransform.Identity, new Networked(), new NetHealth());
        var turret = world.Spawn(new LocalTransform(Vector3.UnitY), new Networked(), new Parent(hull), new NetAim { Shots = 7 });
        world.Spawn(new LocalTransform(Vector3.UnitZ), new Parent(turret));
        return EntityScene.FromWorld(world);
    }

    private static NetHarness Harness(NetworkConditions? conditions = null) => new(conditions, configure: api => api.RegisterScene(s_tank, TankUid));

    private static Entity Copy(NetHarness net, NetHarness.Client client, Entity entity)
    {
        var id = net.ServerTree.World.Read<Networked>(entity).Id;
        Assert.NotEqual(0u, id);
        return client.Api.FindEntity(id);
    }

    private static Entity TurretOf(World world, Entity hull) => Assert.Single(world.Hierarchy.ChildrenOf(hull).ToArray());

    [Fact]
    public void ACopyOfARegisteredSceneIsSpawnedOnEveryClient()
    {
        using var net = Harness();
        var client = net.Join();
        using var arrived = client.Tree.World.ReadEvents<NetworkSpawned>();
        var hull = net.Server.Spawn(s_tank, new LocalTransform(new Vector3(3, 0, 5)), client.Api.LocalPeerId);
        net.ServerTree.World.Get<NetHealth>(hull) = new NetHealth { Points = 40, Shield = 0.5f };
        net.Step(5);

        var world = client.Tree.World;
        var copy = Copy(net, client, hull);
        Assert.Equal(copy, Assert.Single(arrived.Read().ToArray()).Entity);
        Assert.Equal(new Vector3(3, 0, 5), world.Read<LocalTransform>(copy).Translation);
        Assert.Equal(40, world.Read<NetHealth>(copy).Points);
        Assert.Equal(0.5f, world.Read<NetHealth>(copy).Shield);
        Assert.Equal(client.Api.LocalPeerId, world.Read<Networked>(copy).Authority);
        world.Hierarchy.Update();
        var turret = TurretOf(world, copy);
        Assert.Equal(7, world.Read<NetAim>(turret).Shots); // what the scene says and nobody sends
        Assert.Single(world.Hierarchy.ChildrenOf(turret).ToArray());
        Assert.Equal(2, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void ASystemSpawnsThemLikeAnythingElse()
    {
        using var net = Harness();
        var client = net.Join();
        var commands = net.ServerTree.World.GetCommands();
        var hulls = Enumerable.Range(0, 50).Select(i => commands.Spawn(s_tank.Prefab, new LocalTransform(new Vector3(i, 0, 0)))).ToArray();
        net.ServerTree.World.ApplyCommands();
        net.Step(5);

        Assert.All(hulls, (hull, i) => Assert.Equal(i, client.Tree.World.Read<LocalTransform>(Copy(net, client, hull)).Translation.X));
        Assert.Equal(100, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void ChangedFieldsFollowAndOthersAreLeftAlone()
    {
        using var net = Harness();
        var client = net.Join();
        var (server, world) = (net.ServerTree.World, client.Tree.World);
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        net.Step(5);
        var copy = Copy(net, client, hull);
        world.Hierarchy.Update();
        server.Hierarchy.Update();
        var (turret, turretCopy) = (TurretOf(server, hull), TurretOf(world, copy));
        world.Get<NetAim>(turretCopy).Shots = 3;
        world.Get<NetHealth>(copy).Shield = 9; // changed here only: stays until the server's changes

        server.Get<NetHealth>(hull).Points = 1;
        server.Get<NetAim>(turret) = new NetAim { Team = NetTeam.Blue, Shots = 99 };
        net.Step(5);
        Assert.Equal((1, 9f), (world.Read<NetHealth>(copy).Points, world.Read<NetHealth>(copy).Shield));
        Assert.Equal((NetTeam.Blue, 3), (world.Read<NetAim>(turretCopy).Team, world.Read<NetAim>(turretCopy).Shots));
    }

    [Fact]
    public void MotionIsBlendedBetweenSnapshots()
    {
        using var net = Harness();
        var client = net.Join();
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        net.Step(30);
        var copy = Copy(net, client, hull);
        var last = 0f;
        for (var frame = 0; frame < 60; frame++)
        {
            net.ServerTree.World.Get<LocalTransform>(hull).Translation.X += 0.1f;
            net.Step();
            var x = client.Tree.World.Read<LocalTransform>(copy).Translation.X;
            Assert.InRange(x - last, -1e-4f, 0.15f); // no jumps, though only every second frame has a snapshot
            last = x;
        }

        Assert.InRange(last, 4.5f, 5.9f); // a tenth of a second behind
        net.Step(30);
        Assert.Equal(net.ServerTree.World.Read<LocalTransform>(hull).Translation, client.Tree.World.Read<LocalTransform>(copy).Translation);
        Assert.False(ChangesTransforms(net, client), "What stands still is not written again.");
    }

    private static bool ChangesTransforms(NetHarness net, NetHarness.Client client)
    {
        var world = client.Tree.World;
        world.AdvanceChangeTick();
        var since = world.ChangeTick;
        world.AdvanceChangeTick();
        net.Step(4);
        foreach (var chunk in world.Query<LocalTransform>())
        {
            if (chunk.HasChanged<LocalTransform>(since))
                return true;
        }

        return false;
    }

    [Fact]
    public void ComponentsAndTagsComeAndGo()
    {
        using var net = Harness();
        var client = net.Join();
        var (server, world) = (net.ServerTree.World, client.Tree.World);
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        net.Step(5);
        var copy = Copy(net, client, hull);

        server.Add<NetStunned>(hull);
        server.Add(hull, new NetAim { Angle = 2 });
        server.Remove<NetHealth>(hull);
        net.Step(5);
        Assert.True(world.Has<NetStunned>(copy));
        Assert.Equal(2, world.Read<NetAim>(copy).Angle);
        Assert.False(world.Has<NetHealth>(copy));

        server.Remove<NetStunned>(hull);
        server.Add(hull, new NetHealth { Points = 5 });
        net.Step(5);
        Assert.False(world.Has<NetStunned>(copy));
        Assert.Equal(5, world.Read<NetHealth>(copy).Points);
    }

    [Fact]
    public void WhatTheServerDespawnsGoesAndItsPlaceIsUsedAgain()
    {
        using var net = Harness();
        var client = net.Join();
        var (server, world) = (net.ServerTree.World, client.Tree.World);
        using var gone = world.ReadEvents<NetworkDespawned>();
        for (var round = 0; round < 4; round++)
        {
            var before = world.EntityCount;
            var hulls = Enumerable.Range(0, 10).Select(_ => net.Server.Spawn(s_tank, LocalTransform.Identity)).ToArray();
            net.Step(4);
            Assert.Equal(before + 30, world.EntityCount);
            server.Hierarchy.Update();
            server.Hierarchy.Despawn(TurretOf(server, hulls[0]));
            net.Step(4);
            Assert.Equal(before + 28, world.EntityCount);
            foreach (var hull in hulls)
                server.Hierarchy.Despawn(hull);
            net.Step(4);
            Assert.Equal(before, world.EntityCount);
            Assert.Equal(0, client.Api.Stats.NetworkedEntities);
        }

        Assert.NotEmpty(gone.Read().ToArray());
        Assert.InRange(net.Server.Replication.SlotCount, 1, 41);
    }

    [Fact]
    public void ALateClientGetsWhatThereIsWithWhatHangsTogether()
    {
        using var net = Harness();
        var first = net.Join();
        var server = net.ServerTree.World;
        var trailer = net.Server.Spawn(s_tank, new LocalTransform(Vector3.UnitX));
        net.Step(3);
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        server.Hierarchy.Update();
        var lost = TurretOf(server, trailer);
        server.Add(trailer, new Parent(hull)); // its slot comes before its parent's
        server.Hierarchy.Despawn(lost);
        server.Get<NetHealth>(hull).Points = 12;
        net.Step(3);

        var client = net.Join();
        net.Step(3);
        var world = client.Tree.World;
        var (copy, trailerCopy) = (Copy(net, client, hull), Copy(net, client, trailer));
        Assert.Equal(copy, world.Read<Parent>(trailerCopy).Value);
        Assert.Equal(12, world.Read<NetHealth>(copy).Points);
        world.Hierarchy.Update();
        Assert.Empty(world.Hierarchy.ChildrenOf(trailerCopy).ToArray());
        Assert.Equal(first.Api.Stats.NetworkedEntities, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void SomethingNewIsAttachedToWhatIsThereAlready()
    {
        using var net = Harness();
        var client = net.Join();
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        net.Step(5);
        var flag = net.ServerTree.World.Spawn(LocalTransform.Identity, new Networked(), new Parent(hull), new NetHealth());
        net.Step(5);
        Assert.True(client.Api.IsConnected);
        Assert.Equal(Copy(net, client, hull), client.Tree.World.Read<Parent>(Copy(net, client, flag)).Value);
        Assert.Equal(3, client.Api.Stats.NetworkedEntities);
    }

    [Fact]
    public void ScenesInsideASceneAreCountedWithIt()
    {
        using var content = new World();
        var tank = s_tank.Spawn(content);
        var train = content.Spawn(LocalTransform.Identity, new Networked(), new NetHealth());
        content.Add(tank.All[0], new Parent(train));
        var scene = EntityScene.Parse(EntityScene.FromWorld(content).ToJson());
        using var net = new NetHarness(configure: api =>
        {
            api.RegisterScene(s_tank, TankUid); // the inner one as well, which must not be taken for a copy of its own
            api.RegisterScene(scene, "scn_00000000e003");
        });
        var client = net.Join();
        var root = net.Server.Spawn(scene, LocalTransform.Identity);
        var server = net.ServerTree.World;
        server.Hierarchy.Update();
        var hull = TurretOf(server, root);
        server.Get<NetHealth>(hull).Points = 4;
        net.Step(3);

        Assert.Equal(3, client.Api.Stats.NetworkedEntities);
        var copy = Copy(net, client, hull);
        Assert.Equal(4, client.Tree.World.Read<NetHealth>(copy).Points);
        Assert.Equal(Copy(net, client, root), client.Tree.World.Read<Parent>(copy).Value);
    }

    [Fact]
    public void AnEntityOfNoSceneHasItsReplicatedComponents()
    {
        using var net = Harness();
        var client = net.Join();
        var entity = net.ServerTree.World.Spawn(new Networked(), new NetHealth { Points = 3 }, new Countdown());
        net.Step(3);
        var copy = Copy(net, client, entity);
        Assert.Equal(3, client.Tree.World.Read<NetHealth>(copy).Points);
        Assert.False(client.Tree.World.Has<Countdown>(copy));
        Assert.False(client.Tree.World.Has<LocalTransform>(copy));
    }

    [Fact]
    public void EntitiesOfTheLevelAreFoundWheneverAClientLoadsIt()
    {
        using var content = new World();
        var door = content.Spawn(LocalTransform.Identity, new Networked(), new NetHealth());
        content.Spawn(new LocalTransform(Vector3.One), new Networked { Transform = false }, new NetHealth());
        var level = EntityScene.FromWorld(content, new Dictionary<string, Entity> { ["door"] = door });
        using var net = Harness();
        var early = net.Join();
        var late = net.Join();
        net.ServerTree.ChangeScene(level);
        early.Tree.ChangeScene(EntityScene.Parse(level.ToJson()));
        var server = net.ServerTree.World;
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity);
        server.Add(hull, new Parent(server.Resource<SceneEntities>()["door"]));
        net.Step(3);
        server.Get<NetHealth>(server.Resource<SceneEntities>()["door"]).Points = 8;
        server.Get<LocalTransform>(server.Resource<SceneEntities>()["door"]).Translation.Y = 2;
        net.Step(20);
        late.Tree.ChangeScene(EntityScene.Parse(level.ToJson()));
        net.Step(3);

        foreach (var client in (NetHarness.Client[])[early, late])
        {
            var world = client.Tree.World;
            var copy = world.Resource<SceneEntities>()["door"];
            Assert.Equal((8, 2f), (world.Read<NetHealth>(copy).Points, world.Read<LocalTransform>(copy).Translation.Y));
            Assert.Equal(4, client.Api.Stats.NetworkedEntities);
        }

        Assert.Equal(early.Tree.World.Resource<SceneEntities>()["door"], early.Tree.World.Read<Parent>(Copy(net, early, hull)).Value);
        server.Despawn(server.Resource<SceneEntities>()["door"]);
        net.Step(3);
        Assert.False(late.Tree.World.IsAlive(late.Tree.World.Resource<SceneEntities>()["door"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]
    public void EverythingArrivesOverABadNetwork(int budget)
    {
        using var net = Harness(new NetworkConditions { Loss = 0.25f, Duplication = 0.1f, Latency = 0.03f, Jitter = 0.03f });
        net.Server.MaxSnapshotBytes = budget;
        var client = net.Join();
        var server = net.ServerTree.World;
        var random = new Random(3);
        var hulls = Enumerable.Range(0, 30).Select(i => net.Server.Spawn(s_tank, new LocalTransform(new Vector3(i, 0, 0)))).ToList();
        for (var frame = 0; frame < 240; frame++)
        {
            var hull = hulls[random.Next(hulls.Count)];
            server.Get<NetHealth>(hull).Points = frame;
            server.Get<LocalTransform>(hull).Translation.Z = frame;
            if (frame % 20 == 0)
            {
                server.Hierarchy.Despawn(hull);
                hulls.Remove(hull);
                hulls.Add(net.Server.Spawn(s_tank, LocalTransform.Identity));
            }

            if (frame % 15 == 0 && !server.Has<NetStunned>(hulls[0]))
                server.Add<NetStunned>(hulls[0]);
            else if (frame % 15 == 0)
                server.Remove<NetStunned>(hulls[0]);
            net.Step();
        }

        net.Step(180);
        var world = client.Tree.World;
        Assert.Equal(60, client.Api.Stats.NetworkedEntities);
        Assert.All(hulls, hull =>
        {
            var copy = Copy(net, client, hull);
            Assert.Equal(server.Read<NetHealth>(hull).Points, world.Read<NetHealth>(copy).Points);
            Assert.Equal(server.Read<LocalTransform>(hull).Translation, world.Read<LocalTransform>(copy).Translation);
            Assert.Equal(server.Has<NetStunned>(hull), world.Has<NetStunned>(copy));
        });
        if (budget > 0)
            Assert.InRange(net.Server.Stats.LastSnapshotBytes, 0, budget + MessageHeader.Size);
    }

    [Fact]
    public void WhatBelongsToAClientThatLeavesGoesOrStays()
    {
        using var net = Harness();
        var (leaving, staying) = (net.Join(), net.Join());
        var server = net.ServerTree.World;
        var hull = net.Server.Spawn(s_tank, LocalTransform.Identity, leaving.Api.LocalPeerId);
        net.Step(3);
        leaving.Api.Stop();
        Assert.Equal(0, leaving.Tree.World.Query<Networked>().EntityCount);
        net.Step(5);
        Assert.False(server.IsAlive(hull));
        Assert.Equal(0, staying.Api.Stats.NetworkedEntities);

        net.Server.DespawnOwnedOnDisconnect = false;
        hull = net.Server.Spawn(s_tank, LocalTransform.Identity, staying.Api.LocalPeerId);
        net.Step(3);
        staying.Api.Stop();
        net.Step(5);
        Assert.Equal(MultiplayerApi.ServerPeerId, server.Read<Networked>(hull).Authority);
    }

    [Fact]
    public void MotionGoesOnAcrossWorldCells()
    {
        using var net = Harness();
        var client = net.Join();
        var server = net.ServerTree.World;
        var entity = server.Spawn(LocalTransform.Identity, GlobalTransform.Identity, new Networked(), new WorldCell(10, 0, 0));
        net.Step(30);
        var copy = Copy(net, client, entity);
        var last = Place(client.Tree.World, copy);
        Assert.Equal(640, last, 3f);
        for (var frame = 0; frame < 150; frame++)
        {
            server.Get<LocalTransform>(entity).Translation.X += 1;
            net.Step();
            var x = Place(client.Tree.World, copy);
            Assert.InRange(x - last, -1e-3f, 1.6f);
            last = x;
        }

        Assert.Equal(new WorldCell(12, 0, 0), client.Tree.World.Read<WorldCell>(copy));

        static float Place(World world, Entity entity) => (world.Read<WorldCell>(entity).X * WorldCell.Size) + world.Read<LocalTransform>(entity).Translation.X;
    }

    [Fact]
    public void AnAngleTurnsTheShortWayRound()
    {
        using var net = Harness();
        var client = net.Join();
        var server = net.ServerTree.World;
        var entity = server.Spawn(new LocalTransform2D(Vector2.Zero, 3f), new Networked());
        net.Step(30);
        var copy = Copy(net, client, entity);
        server.Get<LocalTransform2D>(entity).Rotation = -3f;
        for (var frame = 0; frame < 30; frame++)
        {
            net.Step();
            Assert.InRange(MathF.Abs(client.Tree.World.Read<LocalTransform2D>(copy).Rotation), 2.99f, 3.3f);
        }
    }

    [Fact]
    public void PeersWithOtherScenesAreRefused()
    {
        using var net = Harness();
        var client = net.AddClient(api => api.RegisterScene(EntityScene.FromWorld(OneNetworked()), "scn_00000000e002"));
        DisconnectReason? reason = null;
        client.Api.Disconnected += why => reason = why;
        net.StepUntil(() => reason is not null);
        Assert.Equal(DisconnectReason.ProtocolMismatch, reason);
        Assert.Throws<ArgumentException>(() => net.CreateApi(NetHarness.CreateTree()).RegisterScene(EntityScene.FromWorld(new World()), "x"));

        static World OneNetworked()
        {
            var world = new World();
            world.Spawn(new Networked());
            return world;
        }
    }

    [Fact]
    public void ANetworkTickAllocatesNothing()
    {
        using var net = Harness();
        var client = net.Join();
        var server = net.ServerTree.World;
        var hulls = Enumerable.Range(0, 200).Select(_ => net.Server.Spawn(s_tank, LocalTransform.Identity)).ToArray();
        void Move()
        {
            foreach (var hull in hulls)
                server.Get<LocalTransform>(hull).Translation.X += 0.1f;
            net.Step(4);
        }

        for (var i = 0; i < 40; i++)
            Move();
        Assert.Equal(400, client.Api.Stats.NetworkedEntities);
        Assert.Equal(0, AllocationGate.SmallestWindow(Move));
    }
}
