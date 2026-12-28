using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#447: the simulation counts from where the player is (<see cref="PhysicsSpace3D.Origin"/>), and nobody notices.</summary>
public sealed class PhysicsOriginTests : IDisposable
{
    private static readonly WorldCell FarAway = new(320, 0, -160); // 20 km

    private readonly PhysicsHarness3D _h = new();

    public PhysicsOriginTests() => WalkSystems.AddSystems(_h.Tree.Schedules);

    public void Dispose() => _h.Dispose();

    private World World => _h.World;

    private static Entity Spawn(PhysicsHarness3D h, WorldCell cell, Vector3 position, Vector3 size, BodyMode mode = BodyMode.Dynamic)
    {
        var entity = h.World.Spawn(new LocalTransform(position), default(GlobalTransform), cell, new Body3D(mode), new Collider3D(new BoxShape3D { Size = size }));
        if (mode != BodyMode.Static)
            h.World.Add(entity, default(BodyVelocity3D));
        return entity;
    }

    private static Entity SpawnWalker(PhysicsHarness3D h, WorldCell cell, Vector3 position, Vector3 walk)
    {
        var entity = Spawn(h, cell, position, Vector3.One, BodyMode.Kinematic);
        h.World.Get<Collider3D>(entity) = new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f });
        h.World.Add(entity, new Character3D { MaxStepHeight = 0.3f });
        h.World.Add(entity, new Walk { Velocity = walk });
        return entity;
    }

    private static WorldPosition PlaceOf(PhysicsHarness3D h, Entity entity) => new(h.World.Read<WorldCell>(entity), h.World.Read<LocalTransform>(entity).Translation);

    // A stack, a pendulum that hangs in the world, a walker who meets a kerb, and what it is all looked at from.
    private static Entity[] SpawnScene(PhysicsHarness3D h, WorldCell cell)
    {
        Spawn(h, cell, new Vector3(0.1f, -0.5f, 0), new Vector3(60, 1, 60), BodyMode.Static);
        Spawn(h, cell, new Vector3(3.3f, 0.1f, 5), new Vector3(1, 0.2f, 4), BodyMode.Static);
        var ball = Spawn(h, cell, new Vector3(-8.7f, 5, 0), new Vector3(0.4f));
        h.World.Spawn(new LocalTransform(new Vector3(-10.1f, 5, 0)), cell, new BodyJoint3D(default, ball), default(JointState));
        return
        [
            Spawn(h, cell, new Vector3(0.3f, 0.5f, 0), Vector3.One), Spawn(h, cell, new Vector3(0.2f, 1.6f, 0.1f), Vector3.One), Spawn(h, cell, new Vector3(0.4f, 2.7f, 0), Vector3.One),
            ball, SpawnWalker(h, cell, new Vector3(0, 0.95f, 5), new Vector3(1.5f, 0, 0)),
        ];
    }

    [Fact]
    public void TwentyKilometresOutEverythingMovesAsAtTheOrigin()
    {
        using var near = new PhysicsHarness3D();
        WalkSystems.AddSystems(near.Tree.Schedules);
        near.World.Spawn(new LocalTransform(new Vector3(0, 2, 0)), default(WorldCell), new StreamingSource());
        World.Spawn(new LocalTransform(new Vector3(0, 2, 0)), FarAway, new StreamingSource());
        var expected = SpawnScene(near, default);
        var actual = SpawnScene(_h, FarAway);

        for (var second = 0; second < 5; second++)
        {
            near.RunSeconds(1);
            _h.RunSeconds(1);
            for (var i = 0; i < expected.Length; i++)
                Assert.Equal(PlaceOf(near, expected[i]).Offset, PlaceOf(_h, actual[i]).Offset); // to the bit
        }

        Assert.Equal(FarAway, _h.Space.Origin);
        Assert.Equal(default, near.Space.Origin);
        Assert.InRange(PlaceOf(_h, actual[4]).Offset.X, 6f, 8f);
    }

    [Fact]
    public void AMoveOfTheOriginChangesNothing()
    {
        using var fixedOne = new PhysicsHarness3D(new PhysicsSettings3D { OriginReach = 0f });
        WalkSystems.AddSystems(fixedOne.Tree.Schedules);
        var cell = new WorldCell(3, 0, 0); // close enough for a simulation that never moves to be a measure
        var expected = SpawnScene(fixedOne, cell);
        var actual = SpawnScene(_h, cell);
        fixedOne.RunSeconds(1);
        _h.RunSeconds(1);
        _h.Space.MoveOrigin(new WorldCell(-29, 2, 30)); // the player is 2 km away
        fixedOne.RunSeconds(1);
        _h.RunSeconds(1);
        _h.Space.MoveOrigin(cell);
        fixedOne.RunSeconds(1);
        _h.RunSeconds(1);

        for (var i = 0; i < expected.Length; i++)
            Assert.True((PlaceOf(fixedOne, expected[i]) - PlaceOf(_h, actual[i])).Length() < 0.02f, $"{i}: {PlaceOf(fixedOne, expected[i])}, {PlaceOf(_h, actual[i])}");
        Assert.True(World.Read<Character3D>(actual[4]).OnFloor);
    }

    [Fact]
    public void WhatSleepsGoesOnSleeping()
    {
        var cell = new WorldCell(40, 0, 0);
        Spawn(_h, cell, new Vector3(0, -0.5f, 0), new Vector3(20, 1, 20), BodyMode.Static);
        var box = Spawn(_h, cell, new Vector3(0.123f, 0.5f, 0), Vector3.One);
        _h.RunSeconds(3);
        Assert.Equal(0, _h.Space.ActiveBodyCount);
        var place = PlaceOf(_h, box);

        _h.Space.MoveOrigin(cell);
        _h.RunSeconds(1);

        Assert.Equal(0, _h.Space.ActiveBodyCount);
        Assert.Equal(place, PlaceOf(_h, box));
        Assert.True(World.Read<BodyVelocity3D>(box).Sleeping);
    }

    [Theory]
    [InlineData(200_000f, 2_100f)]
    [InlineData(10_000_000f, 500_000f)]
    [InlineData(1e9f, 5e7f)]
    public void AJourneyThereAndBackLeavesEverythingWhereItWas(float distance, float step)
    {
        var floor = Spawn(_h, default, new Vector3(3.37f, -0.4877f, 7.77f), new Vector3(20, 1, 20), BodyMode.Static);
        var box = Spawn(_h, default, new Vector3(3.37f, 0.5123f, 7.77f), Vector3.One);
        var player = World.Spawn(new LocalTransform(Vector3.Zero), default(WorldCell), new StreamingSource());
        _h.RunSeconds(3);
        Assert.Equal(0, _h.Space.ActiveBodyCount);
        var places = (PlaceOf(_h, floor), PlaceOf(_h, box));
        var steps = (int)(distance / step);
        for (var i = 1; i <= steps * 2; i++)
        {
            var away = step * (i <= steps ? i : steps * 2 - i);
            var place = new WorldPosition(default, new Vector3(away, 0, away * 0.7f)).Normalized();
            World.Get<WorldCell>(player) = place.Cell;
            World.Get<LocalTransform>(player).Translation = place.Offset;
            _h.Run(1);
        }

        Assert.Equal(default, _h.Space.Origin);
        Assert.True(_h.Query.RayCast(new Vector3(-50, -0.4f, 7.77f), new Vector3(50, -0.4f, 7.77f), out var side));
        Assert.Equal(-6.63f, side.Position.X, 0.0005f);
        _h.Space.ApplyImpulse(box, new Vector3(0, 0.01f, 0)); // wakes it
        _h.RunSeconds(1);
        Assert.Equal(places.Item1, PlaceOf(_h, floor));
        Assert.True((places.Item2 - PlaceOf(_h, box)).Length() < 0.005f, $"{places.Item2}, {PlaceOf(_h, box)}");
    }

    [Fact]
    public void TakingAwayWhatSomethingRestsOnWakesItInTheStepOfAMove()
    {
        var cell = new WorldCell(40, 0, 0);
        var floor = Spawn(_h, cell, new Vector3(0, -0.5f, 0), new Vector3(20, 1, 20), BodyMode.Static);
        var box = Spawn(_h, cell, new Vector3(0, 0.5f, 0), Vector3.One);
        _h.RunSeconds(3);

        World.Get<LocalTransform>(floor).Translation.Y -= 5f;
        _h.Space.MoveOrigin(cell);
        _h.RunSeconds(3);

        Assert.Equal(-4.5f, PlaceOf(_h, box).Offset.Y, 0.03f);
    }

    [Fact]
    public void QueriesAndPushesKeepTheCoordinatesOfTheWorld()
    {
        var cell = new WorldCell(40, 0, 0); // 2,560 m
        World.Spawn(new LocalTransform(new Vector3(2560, 2, 0)), new CameraView());
        var box = Spawn(_h, cell, new Vector3(1, 0, 0), Vector3.One);
        var plain = World.Spawn(new LocalTransform(new Vector3(2565, 0, 0)), default(GlobalTransform), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = Vector3.One }));
        World.Get<Body3D>(box).GravityScale = 0f;
        _h.Run(1);
        Assert.Equal(cell, _h.Space.Origin);

        Assert.True(_h.Query.RayCast(new Vector3(2561, 5, 0), new Vector3(2561, -5, 0), out var hit));
        Assert.Equal((box, new Vector3(2561, 0.5f, 0)), (hit.Entity, hit.Position));
        Assert.True(_h.Query.RayCast(new Vector3(2565, 5, 0), new Vector3(2565, -5, 0), out hit));
        Assert.Equal(plain, hit.Entity);
        Assert.True(_h.Query.ShapeCast(new SphereShape3D { Radius = 0.5f }, new Transform3D(Basis.Identity, new Vector3(2561, 5, 0)), new Vector3(0, -10, 0), out var touch));
        Assert.True(Vector3.Distance(new Vector3(2561, 0.5f, 0), touch.Position) < 0.01f);
        List<Entity> found = [];
        Assert.Equal(1, _h.Query.IntersectPoint(new Vector3(2561, 0, 0), found));
        Assert.Equal(1, _h.Query.IntersectShape(new SphereShape3D { Radius = 0.5f }, new Transform3D(Basis.Identity, new Vector3(2565, 0, 0)), found));
        Assert.Equal([box, plain], found);

        Assert.True(_h.Space.ApplyImpulse(box, new Vector3(0, 0, 1), new Vector3(2561, 0, 0))); // through its middle: no turn
        Assert.True(World.Read<BodyVelocity3D>(box).Angular.Length() < 1e-4f);
        Assert.True(World.Read<BodyVelocity3D>(box).Linear.Z > 0f);
    }

    [Fact]
    public void ItCountsFromTheMiddleOfThePlayers()
    {
        World.Spawn(new LocalTransform(Vector3.Zero), new CameraView()); // does not count beside them
        Spawn(_h, default, Vector3.Zero, Vector3.One, BodyMode.Static);
        World.Spawn(new LocalTransform(new Vector3(1, 0, 0)), new WorldCell(20, 0, 0), new StreamingSource());
        var other = World.Spawn(new LocalTransform(new Vector3(1, 0, 0)), new WorldCell(40, 0, 0), new StreamingSource());
        _h.Run(1);
        Assert.Equal(default, _h.Space.Origin); // 1,920 m

        World.Get<WorldCell>(other).X = 60;
        _h.Run(1);
        Assert.Equal(new WorldCell(40, 0, 0), _h.Space.Origin);

        World.Get<WorldCell>(other).X = 20;
        _h.Run(1);
        Assert.Equal(new WorldCell(40, 0, 0), _h.Space.Origin); // there is no need to go back
    }

    // Cells of ground come and go around a walker in a hurry.
    [Fact]
    public void AWalkOfTwentyKilometresIsSmooth()
    {
        const float speed = 25f;
        var walker = SpawnWalker(_h, default, new Vector3(0, 0.95f, 0), new Vector3(speed, 0, 0));
        World.Add(walker, new StreamingSource());
        var ground = new Queue<Entity>();
        var next = -1;
        var origins = new HashSet<WorldCell>();
        var place = PlaceOf(_h, walker);
        var (worstStep, worstHeight, steps) = (0f, 0f, 0);
        while (place.RelativeTo(default).X < 20_000f)
        {
            for (; next < place.Cell.X + 3; next++)
                ground.Enqueue(Spawn(_h, new WorldCell(next, 0, 0), new Vector3(0, -0.5f, 0), new Vector3(64, 1, 64), BodyMode.Static));
            while (ground.Count > 5)
                World.Despawn(ground.Dequeue());
            _h.Run(1);
            var now = PlaceOf(_h, walker);
            if (++steps > 60)
            {
                worstStep = MathF.Max(worstStep, MathF.Abs((now - place).X - (speed / 60f)));
                worstHeight = MathF.Max(worstHeight, MathF.Abs((now - place).Y));
            }

            place = now;
            origins.Add(_h.Space.Origin);
        }

        Assert.Equal(10, origins.Count); // every 2 km
        Assert.True(worstStep < 0.0005f, $"{worstStep * 1000f} mm along");
        Assert.True(worstHeight < 0.0005f, $"{worstHeight * 1000f} mm up or down");
        Assert.True(World.Read<Character3D>(walker).OnFloor);
    }
}
