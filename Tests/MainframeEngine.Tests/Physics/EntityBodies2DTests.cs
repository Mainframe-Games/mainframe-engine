using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#373: <see cref="Body2D"/>s of entities in the simulation, beside the bodies of nodes. Pixels, Y down.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class EntityBodies2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();
    private readonly RectangleShape2D _box = new() { Size = new Vector2(50) };

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector2 position, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(mode), new Collider2D(_box), default(BodyVelocity2D));

    // Its top is at y = 0.
    private Entity SpawnGround() =>
        World.Spawn(new LocalTransform2D(new Vector2(0, 50)), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = new Vector2(4000, 100) }));

    private Vector2 PositionOf(Entity entity) => World.Read<LocalTransform2D>(entity).Translation;

    [Fact]
    public void ABodyFallsAndComesToRestOnAnother()
    {
        SpawnGround();
        var box = Spawn(new Vector2(0, -300));

        _h.Run(10);
        Assert.InRange(World.Read<BodyVelocity2D>(box).Linear.Y, 140f, 180f);

        _h.RunSeconds(4);
        Assert.InRange(PositionOf(box).Y, -26f, -24f);
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);
        Assert.Equal(PositionOf(box), World.Read<GlobalTransform2D>(box).Value.Origin);
        Assert.Equal(2, _h.Space.ObjectCount);
        Assert.Equal(0, _h.Space.ActiveBodyCount);
    }

    [Fact]
    public void ABodyMovesAsANodesDoes()
    {
        _h.AddGround();
        var node = _h.AddBox(new Vector2(500, -200));
        node.Rotation = 0.4f;
        var box = Spawn(new Vector2(0, -200));
        World.Get<LocalTransform2D>(box).Rotation = 0.4f;

        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            var global = World.Read<GlobalTransform2D>(box).Value; // both as drawn
            Assert.True(Vector2.Distance(node.Position - new Vector2(500, 0), global.Origin) < 0.05f, $"step {i}: {node.Position}, {global.Origin}");
            Assert.Equal(node.Rotation, global.Rotation, 1e-3f);
        }
    }

    [Fact]
    public void NodesAndEntitiesRestOnEachOther()
    {
        _h.AddGround();
        var lower = Spawn(new Vector2(0, -25));
        var upper = _h.AddBox(new Vector2(0, -80));

        _h.RunSeconds(2);

        Assert.InRange(PositionOf(lower).Y, -26f, -24f);
        Assert.InRange(upper.Position.Y, -76f, -73f);
    }

    [Fact]
    public void WhatASystemWritesGoesIntoTheNextStep()
    {
        var box = Spawn(new Vector2(0, -1000));
        _h.Run(5);

        World.Get<BodyVelocity2D>(box).Linear = new Vector2(600, 0);
        _h.Run(1);
        Assert.InRange(PositionOf(box).X, 9f, 10.1f);

        World.Get<LocalTransform2D>(box).Translation = new Vector2(0, -5000);
        _h.Run(1);
        Assert.InRange(PositionOf(box).Y, -5000f, -4990f);
        Assert.InRange(World.Read<BodyVelocity2D>(box).Linear.X, 580f, 600f); // a new place keeps the velocity

        World.Get<Body2D>(box).GravityScale = 0f;
        World.Get<BodyVelocity2D>(box).Linear = default;
        _h.Run(10);
        Assert.Equal(0f, World.Read<BodyVelocity2D>(box).Linear.Y, 1e-3f);
    }

    [Fact]
    public void ASleepingBodyWakesWhenItIsWritten()
    {
        SpawnGround();
        var box = Spawn(new Vector2(0, -25));
        _h.RunSeconds(2);
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);

        World.Get<BodyVelocity2D>(box).Linear = new Vector2(0, -300);
        _h.Run(5);

        Assert.False(World.Read<BodyVelocity2D>(box).Sleeping);
        Assert.InRange(PositionOf(box).Y, -50f, -40f);
    }

    [Fact]
    public void AKinematicBodyPushesOnItsWay()
    {
        SpawnGround();
        var pusher = Spawn(new Vector2(-200, -25), BodyMode.Kinematic);
        var box = Spawn(new Vector2(0, -25));
        _h.RunSeconds(1.5f); // both are asleep
        for (var i = 0; i < 60; i++)
        {
            World.Get<LocalTransform2D>(pusher).Translation.X += 200f / 60f;
            _h.Run(1);
        }

        Assert.Equal(0f, PositionOf(pusher).X, 1e-2f);
        Assert.InRange(PositionOf(box).X, 48f, 90f);
        var stopped = PositionOf(pusher);
        _h.Run(5);
        Assert.True(Vector2.Distance(stopped, PositionOf(pusher)) < 0.01f);
    }

    [Fact]
    public void AKinematicBodyMovesByItsVelocityHoweverSlow()
    {
        var platform = Spawn(Vector2.Zero, BodyMode.Kinematic);
        World.Get<BodyVelocity2D>(platform).Linear = new Vector2(2, 0); // Box2D would let it fall asleep
        _h.RunSeconds(5);
        Assert.Equal(10f, PositionOf(platform).X, 0.05f);

        World.Get<LocalTransform2D>(platform).Translation = new Vector2(500, 0); // taken there, and on by its velocity
        _h.Run(61);
        Assert.Equal(502f, PositionOf(platform).X, 0.05f);

        World.Get<BodyVelocity2D>(platform).Linear = default;
        _h.RunSeconds(2);
        Assert.Equal(0, _h.Space.ActiveBodyCount);
    }

    [Theory]
    [InlineData(BodyMode.Static)]
    [InlineData(BodyMode.Kinematic)]
    public void WhatSleepsOnABodyFallsWhenThatGoesAway(BodyMode mode)
    {
        var floor = Spawn(Vector2.Zero, mode);
        var box = Spawn(new Vector2(0, -50));
        _h.RunSeconds(2);
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);

        World.Get<LocalTransform2D>(floor).Translation = new Vector2(500, 0);
        _h.RunSeconds(1);
        Assert.True(PositionOf(box).Y > 100f);
    }

    [Fact]
    public void ALiftTakesUpWhatSleepsOnIt()
    {
        var lift = Spawn(Vector2.Zero, BodyMode.Kinematic);
        var box = Spawn(new Vector2(0, -50));
        _h.RunSeconds(2);
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);

        World.Get<BodyVelocity2D>(lift).Linear = new Vector2(0, -100);
        _h.RunSeconds(1);

        Assert.InRange(PositionOf(box).Y - PositionOf(lift).Y, -52f, -48f);
        Assert.Equal(-100f, PositionOf(lift).Y, 0.1f);
    }

    [Fact]
    public void ADespawnedBodyIsGone()
    {
        var ground = SpawnGround();
        var box = Spawn(new Vector2(0, -25));
        _h.RunSeconds(2);
        Assert.True(World.Read<BodyVelocity2D>(box).Sleeping);

        World.Despawn(ground);
        _h.RunSeconds(1);

        Assert.True(PositionOf(box).Y > 200f);
        Assert.Equal(1, _h.Space.ObjectCount);

        World.Remove<Body2D>(box);
        var at = PositionOf(box);
        _h.Run(2);
        Assert.Equal(at, PositionOf(box));
        Assert.Equal(0, _h.Space.ObjectCount);
    }

    [Fact]
    public void ACopyHasABodyOfItsOwn()
    {
        var box = Spawn(new Vector2(0, -1000));
        _h.Run(5);
        var prefab = Prefab.Capture(World, box);
        var copy = World.Spawn(prefab);
        World.Set(copy, new LocalTransform2D(new Vector2(500, -1000)));

        _h.Run(5);

        Assert.Equal(2, _h.Space.ObjectCount);
        Assert.Equal(0f, PositionOf(box).X, 1e-2f);
        Assert.Equal(500f, PositionOf(copy).X, 1e-2f);
    }

    [Fact]
    public void ABodyMovesSmoothlyBetweenTheSteps()
    {
        var box = Spawn(new Vector2(0, 0));
        ref var body = ref World.Get<Body2D>(box);
        (body.GravityScale, body.LinearDamping, body.AngularDamping) = (0f, 0f, 0f);
        World.Set(box, new BodyVelocity2D(new Vector2(600, 0), 6f)); // 10 px and 0.1 rad a step, several times past half a turn
        _h.Run(4);
        var last = World.Read<GlobalTransform2D>(box).Value;
        for (var i = 0; i < 200; i++)
        {
            _h.Run(1, PhysicsHarness2D.Step / 4f);
            var now = World.Read<GlobalTransform2D>(box).Value;
            if (i > 0)
            {
                Assert.Equal(2.5f, now.Origin.X - last.Origin.X, 0.05f);
                Assert.Equal(0.025f, BodyRecord2D.AngleBetween(last.Rotation, now.Rotation), 5e-3f);
            }

            last = now;
        }
    }

    [Fact]
    public void AnAttachedBodyFollowsAndFallsWhenLetGo()
    {
        var hand = World.Spawn(new LocalTransform2D(new Vector2(0, -500)), default(GlobalTransform2D));
        var held = Spawn(new Vector2(100, 0));
        World.Add(held, new Parent(hand));
        _h.Run(30);
        Assert.True(_h.Query.RayCast(new Vector2(100, -800), new Vector2(100, 0), out var hit));
        Assert.Equal(-525f, hit.Position.Y, 1f);
        Assert.Equal(new Vector2(100, 0), PositionOf(held));

        World.Get<LocalTransform2D>(hand).Translation = new Vector2(0, -600);
        _h.Run(3);
        Assert.True(_h.Query.RayCast(new Vector2(100, -800), new Vector2(100, 0), out hit));
        Assert.Equal(-625f, hit.Position.Y, 1f);

        World.Remove<Parent>(held);
        World.Set(held, new LocalTransform2D(new Vector2(100, -600)));
        _h.Run(30);
        Assert.InRange(PositionOf(held).Y, -520f, -450f);
    }

    [Fact]
    public void QueriesNameTheEntity()
    {
        var box = Spawn(new Vector2(0, -500), BodyMode.Static);
        var below = Spawn(new Vector2(0, -200), BodyMode.Static);
        var node = _h.AddStaticBox(new Vector2(500, -500), new Vector2(50));
        _h.Run(1);

        Assert.True(_h.Query.RayCast(new Vector2(0, -800), Vector2.Zero, out var hit));
        Assert.Equal(box, hit.Entity);
        Assert.Null(hit.Collider);
        Assert.True(_h.Query.RayCast(new Vector2(0, -800), Vector2.Zero, box, out hit));
        Assert.Equal(below, hit.Entity);
        Assert.True(_h.Query.RayCast(new Vector2(500, -800), new Vector2(500, 0), out hit));
        Assert.Same(node, hit.Collider);
        Assert.True(hit.Entity.IsNull);

        Assert.True(_h.Query.ShapeCast(_box, Transform2D.FromTrs(new Vector2(0, -800), 0f, Vector2.One), new Vector2(0, 600), out var cast));
        Assert.Equal(box, cast.Entity);
        var over = Transform2D.FromTrs(new Vector2(0, -520), 0f, Vector2.One);
        var found = new List<Entity>();
        Assert.Equal(1, _h.Query.IntersectShape(_box, over, found));
        Assert.Equal([box], found);
        Assert.Equal(0, _h.Query.IntersectShape(_box, over, new List<Node2D>()));
        Assert.Equal(0, _h.Query.IntersectPoint(new Vector2(0, -500), new List<Node2D>()));
    }

    [Fact]
    public void AreasAndContactMonitorsLeaveEntitiesOut()
    {
        _h.AddGround();
        var seen = 0;
        var area = new Area2D { Position = new Vector2(0, -25) };
        area.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(200) } });
        area.BodyEntered += _ => seen++;
        _h.Add(area);
        var node = _h.AddBox(new Vector2(500, -80));
        node.ContactMonitor = true;
        node.BodyEntered += _ => seen++;
        Spawn(new Vector2(0, -25));
        Spawn(new Vector2(500, -25));

        _h.Run(30);

        Assert.Equal(1, seen); // the ground in the area
    }

    [Fact]
    public void ImpulsesAddToTheVelocity()
    {
        var box = Spawn(new Vector2(0, -1000));
        _h.Run(1);
        World.Get<BodyVelocity2D>(box).Linear = new Vector2(100, 0);

        Assert.True(_h.Space.ApplyImpulse(box, new Vector2(200, 0)));

        Assert.Equal(300f, World.Read<BodyVelocity2D>(box).Linear.X, 0.01f);
        _h.Run(1);
        Assert.InRange(World.Read<BodyVelocity2D>(box).Linear.X, 290f, 300f);
        Assert.True(_h.Space.ApplyForce(box, new Vector2(600, 0)));
        _h.Run(1);
        Assert.InRange(World.Read<BodyVelocity2D>(box).Linear.X, 305f, 311f);
    }

    [Fact]
    public void ShapesScaleAndSitWhereTheyArePut()
    {
        SpawnGround();
        var tall = World.Spawn(new LocalTransform2D(new Vector2(0, -5), 0f, new Vector2(1, 2)), new Body2D(1f), new Collider2D(_box, new Vector2(0, -25))); // its origin at its feet
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, -1f, 1f);

        World.Get<Collider2D>(tall).Offset = Vector2.Zero;
        World.Get<LocalTransform2D>(tall).Translation.Y = -55f;
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, -51f, -49f);

        _box.Size = new Vector2(50, 100);
        World.Get<Collider2D>(tall).Offset = Vector2.Zero;
        World.Get<LocalTransform2D>(tall).Translation.Y = -110f;
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(tall).Y, -101f, -99f);
    }

    [Fact]
    public void AChangeOfModeOrLayerTakesEffect()
    {
        SpawnGround();
        var box = Spawn(new Vector2(0, -300), BodyMode.Static);
        _h.Run(30);
        Assert.Equal(-300f, PositionOf(box).Y);

        World.Get<Body2D>(box).Mode = BodyMode.Dynamic;
        _h.RunSeconds(3);
        Assert.InRange(PositionOf(box).Y, -26f, -24f);

        ref var body = ref World.Get<Body2D>(box);
        (body.Layer, body.Mask) = (2, 2);
        _h.RunSeconds(1);
        Assert.True(PositionOf(box).Y > 100f);
    }

    [Fact]
    public void AShapeThatCannotBeUsedTouchesNothing()
    {
        SpawnGround();
        var box = Spawn(new Vector2(0, -100));
        World.Set(box, new Collider2D(new SegmentShape2D()));
        _h.RunSeconds(1);
        Assert.True(PositionOf(box).Y > 100f);
    }

    [Fact]
    public void ManyBodiesSyncWithoutAllocating()
    {
        World.Spawn(new LocalTransform2D(new Vector2(0, 50)), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = new Vector2(200000, 100) }));
        for (var i = 0; i < 2000; i++)
        {
            var box = Spawn(new Vector2(i * 70 - 70000, -25));
            World.Get<Body2D>(box).CanSleep = false;
        }

        _h.Run(60);
        PhysicsSpace2D.MeasureLibraryAllocations = true;
        try
        {
            Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10), excluded: () => _h.Space.LibraryAllocatedBytes));
        }
        finally
        {
            PhysicsSpace2D.MeasureLibraryAllocations = false;
        }

        Assert.Equal(2001, _h.Space.ObjectCount);
        Assert.Equal(2000, _h.Space.ActiveBodyCount);
    }
}
