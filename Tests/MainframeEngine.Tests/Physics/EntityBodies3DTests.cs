using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#372: <see cref="Body3D"/>s of entities in the simulation, beside the bodies of nodes.</summary>
public sealed class EntityBodies3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();
    private readonly BoxShape3D _box = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector3 position, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(mode), new Collider3D(_box), default(BodyVelocity3D));

    private Entity SpawnFloor() =>
        World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(40, 1, 40) }));

    private Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    [Fact]
    public void ABodyFallsAndComesToRestOnAnother()
    {
        SpawnFloor();
        var box = Spawn(new Vector3(0, 3, 0));

        _h.Run(10);
        Assert.InRange(World.Read<BodyVelocity3D>(box).Linear.Y, -1.8f, -1.4f);

        _h.RunSeconds(4);
        Assert.InRange(PositionOf(box).Y, 0.47f, 0.51f);
        Assert.True(World.Read<BodyVelocity3D>(box).Sleeping);
        Assert.Equal(PositionOf(box), World.Read<GlobalTransform>(box).Translation);
        Assert.Equal(2, _h.Space.ObjectCount);
    }

    [Fact]
    public void ABodyFallsAsANodesDoes()
    {
        var node = _h.AddBox(new Vector3(5, 10, 0));
        var box = Spawn(new Vector3(0, 10, 0));

        for (var i = 0; i < 30; i++)
        {
            _h.Run(1);
            Assert.Equal(node.Position.Y, World.Read<GlobalTransform>(box).Translation.Y, 1e-5f); // both as drawn
        }
    }

    [Fact]
    public void NodesAndEntitiesRestOnEachOther()
    {
        _h.AddFloor();
        var lower = Spawn(new Vector3(0, 0.5f, 0));
        var upper = _h.AddBox(new Vector3(0, 1.6f, 0));

        _h.RunSeconds(2);

        Assert.InRange(PositionOf(lower).Y, 0.45f, 0.51f);
        Assert.InRange(upper.Position.Y, 1.42f, 1.51f);
    }

    [Fact]
    public void WhatASystemWritesGoesIntoTheNextStep()
    {
        var box = Spawn(new Vector3(0, 10, 0));
        _h.Run(5);

        World.Get<BodyVelocity3D>(box).Linear = new Vector3(6, 0, 0);
        _h.Run(1);
        Assert.InRange(PositionOf(box).X, 0.09f, 0.101f);

        World.Get<LocalTransform>(box).Translation = new Vector3(0, 50, 0);
        _h.Run(1);
        Assert.InRange(PositionOf(box).Y, 49.9f, 50f);
        Assert.InRange(World.Read<BodyVelocity3D>(box).Linear.X, 5.8f, 6f); // a new place keeps the velocity

        World.Get<Body3D>(box).GravityScale = 0f;
        World.Get<BodyVelocity3D>(box).Linear = default;
        _h.Run(10);
        Assert.Equal(0f, World.Read<BodyVelocity3D>(box).Linear.Y, 1e-5f);
    }

    [Fact]
    public void AKinematicBodyPushesOnItsWay()
    {
        SpawnFloor();
        var pusher = Spawn(new Vector3(-2, 0.5f, 0), BodyMode.Kinematic);
        var box = Spawn(new Vector3(0, 0.5f, 0));
        for (var i = 0; i < 60; i++)
        {
            World.Get<LocalTransform>(pusher).Translation.X += 2f / 60f;
            _h.Run(1);
        }

        Assert.Equal(0f, PositionOf(pusher).X, 1e-4f);
        Assert.InRange(PositionOf(box).X, 0.9f, 1.6f);
        var stopped = PositionOf(pusher);
        _h.Run(5);
        Assert.Equal(stopped, PositionOf(pusher));
    }

    [Fact]
    public void AKinematicBodyMovesByItsVelocity()
    {
        var platform = Spawn(Vector3.Zero, BodyMode.Kinematic);
        World.Get<BodyVelocity3D>(platform).Linear = Vector3.UnitX;
        _h.Run(60);
        Assert.Equal(1f, PositionOf(platform).X, 1e-3f);

        World.Get<LocalTransform>(platform).Translation = new Vector3(5, 0, 0); // taken there, and on by its velocity
        _h.Run(61);
        Assert.Equal(6f, PositionOf(platform).X, 1e-3f);
    }

    [Fact]
    public void ADespawnedBodyIsGone()
    {
        var floor = SpawnFloor();
        var box = Spawn(new Vector3(0, 0.5f, 0));
        _h.RunSeconds(2);
        Assert.True(World.Read<BodyVelocity3D>(box).Sleeping);

        World.Despawn(floor);
        _h.RunSeconds(1);

        Assert.True(PositionOf(box).Y < -2f);
        Assert.Equal(1, _h.Space.ObjectCount);

        World.Remove<Body3D>(box);
        var at = PositionOf(box);
        _h.Run(2);
        Assert.Equal(at, PositionOf(box));
    }

    [Fact]
    public void ACopyHasABodyOfItsOwn()
    {
        var box = Spawn(new Vector3(0, 10, 0));
        _h.Run(5);
        using var prefab = new Disposable(Prefab.Capture(World, box));
        var copy = World.Spawn(prefab.Value, new LocalTransform(new Vector3(5, 10, 0)));

        _h.Run(5);

        Assert.Equal(2, _h.Space.ObjectCount);
        Assert.Equal(0f, PositionOf(box).X, 1e-4f);
        Assert.Equal(5f, PositionOf(copy).X, 1e-4f);
    }

    [Fact]
    public void ABodyMovesSmoothlyBetweenTheSteps()
    {
        var box = Spawn(new Vector3(0, 10, 0));
        World.Get<Body3D>(box).GravityScale = 0f;
        World.Get<Body3D>(box).LinearDamping = 0f;
        World.Get<BodyVelocity3D>(box).Linear = new Vector3(6, 0, 0); // 0.1 m a step
        _h.Run(4);
        var last = World.Read<GlobalTransform>(box).Translation.X;
        for (var i = 0; i < 12; i++)
        {
            _h.Run(1, PhysicsHarness3D.Step / 4f);
            var x = World.Read<GlobalTransform>(box).Translation.X;
            if (i > 0)
                Assert.Equal(0.025f, x - last, 1e-3f);
            last = x;
        }
    }

    [Fact]
    public void AnAttachedBodyFollowsAndFallsWhenLetGo()
    {
        var hand = World.Spawn(new LocalTransform(new Vector3(0, 5, 0)), default(GlobalTransform));
        var held = Spawn(new Vector3(1, 0, 0));
        World.Add(held, new Parent(hand));
        _h.Run(30);
        Assert.True(_h.Query.RayCast(new Vector3(1, 8, 0), new Vector3(1, 0, 0), out var hit));
        Assert.Equal(5.5f, hit.Position.Y, 1e-2f);
        Assert.Equal(new Vector3(1, 0, 0), PositionOf(held));

        World.Get<LocalTransform>(hand).Translation = new Vector3(0, 6, 0);
        _h.Run(3);
        Assert.True(_h.Query.RayCast(new Vector3(1, 8, 0), new Vector3(1, 0, 0), out hit));
        Assert.Equal(6.5f, hit.Position.Y, 1e-2f);

        World.Remove<Parent>(held);
        World.Set(held, new LocalTransform(new Vector3(1, 6, 0)));
        _h.Run(30);
        Assert.InRange(PositionOf(held).Y, 4.5f, 5.2f);
    }

    [Fact]
    public void QueriesNameTheEntity()
    {
        var box = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        var below = Spawn(new Vector3(0, 2, 0), BodyMode.Static);
        var node = _h.AddStaticBox(new Vector3(5, 5, 0), Vector3.One);
        _h.Run(1);

        Assert.True(_h.Query.RayCast(new Vector3(0, 8, 0), Vector3.Zero, out var hit));
        Assert.Equal(box, hit.Entity);
        Assert.Null(hit.Collider);
        Assert.True(_h.Query.RayCast(new Vector3(0, 8, 0), Vector3.Zero, box, out hit));
        Assert.Equal(below, hit.Entity);
        Assert.True(_h.Query.RayCast(new Vector3(5, 8, 0), new Vector3(5, 0, 0), out hit));
        Assert.Same(node, hit.Collider);
        Assert.True(hit.Entity.IsNull);

        Assert.True(_h.Query.ShapeCast(_box, new Transform3D(Basis.Identity, new Vector3(0, 8, 0)), new Vector3(0, -6, 0), out var cast));
        Assert.Equal(box, cast.Entity);
        var found = new List<Entity>();
        Assert.Equal(1, _h.Query.IntersectShape(_box, new Transform3D(Basis.Identity, new Vector3(0, 5.5f, 0)), found));
        Assert.Equal([box], found);
        var nodes = new List<CollisionObject3D>();
        Assert.Equal(0, _h.Query.IntersectShape(_box, new Transform3D(Basis.Identity, new Vector3(0, 5.5f, 0)), nodes));
    }

    [Fact]
    public void ACharacterNodeStandsOnAnEntityAndClimbsIt()
    {
        SpawnFloor();
        World.Spawn(new LocalTransform(new Vector3(2, 0.1f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(2, 0.2f, 2) }));
        var walker = new WalkerCharacter3D { Position = new Vector3(0, 1, 0), MaxStepHeight = 0.3f, Walk = new Vector3(2, 0, 0) };
        walker.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        _h.Add(walker);

        _h.RunSeconds(1);

        Assert.True(walker.IsOnFloor());
        Assert.InRange(walker.Position.Y, 1.08f, 1.13f);
    }

    [Fact]
    public void ImpulsesAddToTheVelocity()
    {
        var box = Spawn(new Vector3(0, 10, 0));
        Assert.False(_h.Server.FindSpace(_h.Tree.Root.World3D)?.ApplyImpulse(box, Vector3.UnitX) ?? false);
        _h.Run(1);
        World.Get<BodyVelocity3D>(box).Linear = new Vector3(1, 0, 0);

        Assert.True(_h.Space.ApplyImpulse(box, new Vector3(2, 0, 0)));

        Assert.Equal(3f, World.Read<BodyVelocity3D>(box).Linear.X, 1e-4f);
        _h.Run(1);
        Assert.InRange(World.Read<BodyVelocity3D>(box).Linear.X, 2.9f, 3f);
    }

    [Fact]
    public void ShapesScaleAndSitWhereTheyArePut()
    {
        SpawnFloor();
        var tall = World.Spawn(new LocalTransform(new Vector3(0, 1.1f, 0), Quaternion.Identity, new Vector3(1, 2, 1)), new Body3D(1f),
            new Collider3D(_box, new Vector3(0, 0.5f, 0))); // its origin at its feet
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, -0.04f, 0.01f);

        World.Get<Collider3D>(tall).Offset = Vector3.Zero;
        World.Get<LocalTransform>(tall).Translation.Y = 1.1f;
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, 0.96f, 1.01f);

        _box.Size = new Vector3(1, 2, 1);
        World.Get<Collider3D>(tall).Offset = Vector3.Zero;
        World.Get<LocalTransform>(tall).Translation.Y = 2.2f;
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, 1.96f, 2.01f);
    }

    [Fact]
    public void ABodyInAnotherCellIsWhereItsCellIs()
    {
        SpawnFloor();
        var box = World.Spawn(new LocalTransform(new Vector3(-54, 2, 0)), default(GlobalTransform), new WorldCell(1, 0, 0), new Body3D(1f), new Collider3D(_box));

        _h.RunSeconds(3);

        Assert.InRange(PositionOf(box).Y, 0.45f, 0.51f); // the floor is at x = 10 = 64 - 54
        Assert.True(_h.Query.RayCast(new Vector3(10, 5, 0), new Vector3(10, -5, 0), out var hit));
        Assert.Equal(box, hit.Entity);
    }

    [Fact]
    public void AChangeOfModeTakesEffect()
    {
        SpawnFloor();
        var box = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        _h.Run(30);
        Assert.Equal(5f, PositionOf(box).Y);

        World.Get<Body3D>(box).Mode = BodyMode.Dynamic;
        _h.RunSeconds(3);
        Assert.InRange(PositionOf(box).Y, 0.45f, 0.51f);
    }

    [Fact]
    public void ManyBodiesStepWithoutAllocating()
    {
        World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(400, 1, 400) }));
        for (var i = 0; i < 2000; i++)
        {
            var box = Spawn(new Vector3(i % 50 * 1.5f - 37, 0.5f, i / 50 * 1.5f - 30));
            World.Get<Body3D>(box).CanSleep = false;
        }

        _h.Run(60);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10)));
        Assert.Equal(2001, _h.Space.ObjectCount);
        Assert.Equal(2000, _h.Space.ActiveBodyCount);
    }

    private sealed class Disposable(Prefab value) : IDisposable
    {
        public Prefab Value => value;

        public void Dispose()
        {
        }
    }
}
