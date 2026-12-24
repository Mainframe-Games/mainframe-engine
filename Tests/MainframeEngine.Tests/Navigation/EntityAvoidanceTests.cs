using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>#369: entities with an <see cref="AvoidanceAgent2D"/> avoid each other, nodes and obstacles, the same on any number of workers.</summary>
public sealed class EntityAvoidanceTests
{
    private const float Speed = 100f;

    private static Entity Walker(SceneTree tree, Vector2 from, Vector2 to, float radius = 10f) =>
        tree.World.Spawn(new LocalTransform2D(from), new AvoidanceAgent2D(radius, Speed), default(AvoidanceVelocity2D), new Goal { Value = to });

    private static Vector2 At(SceneTree tree, Entity entity) => tree.World.Read<LocalTransform2D>(entity).Translation;

    private static List<Entity> Ring(NavigationHarness h, int count)
    {
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var entities = new List<Entity>();
        for (var i = 0; i < count; i++)
        {
            var offset = new Vector2(MathF.Cos(i * MathF.Tau / count), MathF.Sin(i * MathF.Tau / count)) * count * 1.5f;
            entities.Add(Walker(h.Tree, offset, -offset, 4f));
        }

        return entities;
    }

    [Fact]
    public void TwoEntitiesHeadOnPassWithoutTouching()
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var a = Walker(h.Tree, Vector2.Zero, new Vector2(400, 0));
        var b = Walker(h.Tree, new Vector2(400, 0), Vector2.Zero);
        var closest = float.PositiveInfinity;
        for (var i = 0; i < 600; i++)
        {
            h.Run(1);
            closest = MathF.Min(closest, Vector2.Distance(At(h.Tree, a), At(h.Tree, b)));
        }

        Assert.True(closest >= 19.5f, $"closest {closest}");
        Assert.True(Vector2.Distance(At(h.Tree, a), new Vector2(400, 0)) < 1f, $"a at {At(h.Tree, a)}");
        Assert.True(Vector2.Distance(At(h.Tree, b), Vector2.Zero) < 1f, $"b at {At(h.Tree, b)}");
    }

    [Fact]
    public void AnEntityAndANodeMakeWayForEachOther()
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var node = h.AddAvoider(new Vector2(0, 0), new Vector2(400, 0));
        var entity = Walker(h.Tree, new Vector2(400, 0), Vector2.Zero);
        float closest = float.PositiveInfinity, nodeSwerve = 0f, entitySwerve = 0f;
        for (var i = 0; i < 600; i++)
        {
            h.Run(1);
            closest = MathF.Min(closest, Vector2.Distance(node.GlobalPosition, At(h.Tree, entity)));
            nodeSwerve = MathF.Max(nodeSwerve, MathF.Abs(node.GlobalPosition.Y));
            entitySwerve = MathF.Max(entitySwerve, MathF.Abs(At(h.Tree, entity).Y));
        }

        Assert.True(closest >= 19.5f, $"closest {closest}");
        Assert.True(nodeSwerve > 1f && entitySwerve > 1f, $"swerved {nodeSwerve} and {entitySwerve}");
    }

    [Fact]
    public void ObstaclesOfBothKindsAreGoneRound()
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        h.Add(new NavigationObstacle2D { Position = new Vector2(200, 22), Vertices = [new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)] });
        h.Tree.World.Spawn(new LocalTransform2D(new Vector2(400, 5)), new AvoidanceObstacle2D(30f));
        var walker = Walker(h.Tree, Vector2.Zero, new Vector2(600, 0));
        var closest = float.PositiveInfinity;
        for (var i = 0; i < 900; i++)
        {
            h.Run(1);
            var p = At(h.Tree, walker);
            Assert.False(p.X is > 175 and < 225 && p.Y is > -3 and < 47, $"in the polygon at {p}");
            closest = MathF.Min(closest, Vector2.Distance(p, new Vector2(400, 5)));
        }

        Assert.True(closest >= 39.5f, $"closest to the round one {closest}");
        Assert.True(Vector2.Distance(At(h.Tree, walker), new Vector2(600, 0)) < 1f, $"at {At(h.Tree, walker)}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneMakesWayAloneByMaskOrPriority(bool byMask)
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var a = Walker(h.Tree, Vector2.Zero, new Vector2(400, 0));
        var b = Walker(h.Tree, new Vector2(400, 0), Vector2.Zero);
        if (byMask)
            h.World.Get<AvoidanceAgent2D>(a).Mask = 2; // it sees nothing on layer 1, and the other sees it
        else
            h.World.Get<AvoidanceAgent2D>(b).Priority = 0.5f;
        float closest = float.PositiveInfinity, first = 0f, second = 0f;
        for (var i = 0; i < 600; i++)
        {
            h.Run(1);
            closest = MathF.Min(closest, Vector2.Distance(At(h.Tree, a), At(h.Tree, b)));
            first = MathF.Max(first, MathF.Abs(At(h.Tree, a).Y));
            second = MathF.Max(second, MathF.Abs(At(h.Tree, b).Y));
        }

        Assert.Equal(0f, first);
        Assert.True(second > 5f && closest >= 19.5f, $"swerved {second}, closest {closest}");
    }

    [Fact]
    public void TheSafeVelocityIsNoFasterThanTheMost()
    {
        using var h = new NavigationHarness(physics: false);
        var entity = h.World.Spawn(LocalTransform2D.Identity, new AvoidanceAgent2D(10f, 50f), new AvoidanceVelocity2D { Preferred = new Vector2(500, 0) });
        h.Run(1);
        Assert.Equal(new Vector2(50, 0), h.World.Read<AvoidanceVelocity2D>(entity).Safe);
        h.World.Get<AvoidanceVelocity2D>(entity).Preferred = new Vector2(0, 20);
        h.Run(1);
        Assert.Equal(new Vector2(0, 20), h.World.Read<AvoidanceVelocity2D>(entity).Safe);
    }

    // The obstacle moves into the walker, which may be a little late.
    [Theory]
    [InlineData(false, 100f, 25f - 1.5f)]
    [InlineData(true, 40f, 10f - 1.5f)] // how an outline moves is not foreseen
    public void WhatMovesIsKeptClearOf(bool outline, float speed, float clear)
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var square = new NavigationPolygon { Outlines = [[new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)]] };
        var obstacle = outline ? new AvoidanceObstacle2D { Outline = ResourceHandle.Of(square) } : new AvoidanceObstacle2D(15f);
        obstacle.Velocity = new Vector2(0, speed);
        var mover = h.World.Spawn(new LocalTransform2D(new Vector2(200, outline ? -150 : -200)), obstacle);
        var walker = Walker(h.Tree, Vector2.Zero, new Vector2(400, 0));
        var closest = float.PositiveInfinity;
        for (var i = 0; i < 900; i++)
        {
            h.World.Get<LocalTransform2D>(mover).Translation.Y += speed / 60f;
            h.Run(1);
            var (p, c) = (At(h.Tree, walker), At(h.Tree, mover));
            closest = MathF.Min(closest, Vector2.Distance(p, outline ? Vector2.Clamp(p, c - new Vector2(20), c + new Vector2(20)) : c));
        }

        Assert.True(closest >= clear, $"closest {closest}");
        Assert.True(Vector2.Distance(At(h.Tree, walker), new Vector2(400, 0)) < 1f, $"at {At(h.Tree, walker)}");
    }

    [Fact]
    public void OneThatWantsToStayIsPassed()
    {
        using var h = new NavigationHarness(physics: false);
        EntityWalkSystems.AddSystems(h.Tree.Schedules);
        var standing = h.World.Spawn(new LocalTransform2D(new Vector2(200, 3)), new AvoidanceAgent2D(10f, Speed) { Mask = 0 }, default(AvoidanceVelocity2D));
        var walker = Walker(h.Tree, Vector2.Zero, new Vector2(400, 0));
        var closest = float.PositiveInfinity;
        for (var i = 0; i < 600; i++)
        {
            h.Run(1);
            closest = MathF.Min(closest, Vector2.Distance(At(h.Tree, walker), At(h.Tree, standing)));
        }

        Assert.Equal(new Vector2(200, 3), At(h.Tree, standing));
        Assert.True(closest >= 19.5f, $"closest {closest}");
        Assert.True(Vector2.Distance(At(h.Tree, walker), new Vector2(400, 0)) < 1f);
    }

    // Sixteen along their paths through a gap of 64 pixels, whose wall is solid cells for the paths and outlines for avoidance.
    [Fact]
    public void ACrowdGoesThroughAGapWithoutTouching()
    {
        using var h = new NavigationHarness(physics: false);
        h.Cells(32, 16, 16f, out var cells);
        for (var y = 0; y < 16; y++)
        {
            cells.SetCellSolid(new Vector2I(15, y), y is < 6 or >= 10);
            cells.SetCellSolid(new Vector2I(16, y), y is < 6 or >= 10);
        }

        var wall = new NavigationPolygon { Outlines = [[new(240, 0), new(272, 0), new(272, 96), new(240, 96)], [new(240, 160), new(272, 160), new(272, 256), new(240, 256)]] };
        h.World.Spawn(LocalTransform2D.Identity, new AvoidanceObstacle2D { Outline = ResourceHandle.Of(wall) });
        CrowdSystems.AddSystems(h.Tree.Schedules);
        var crowd = new List<Entity>();
        for (var i = 0; i < 16; i++)
        {
            var start = new Vector2(48 + i % 4 * 24, 92 + i / 4 * 24);
            crowd.Add(h.World.Spawn(new LocalTransform2D(start), new PathAgent2D(new Vector2(512 - start.X, start.Y)) { TargetDesiredDistance = 4f, PathDesiredDistance = 12f },
                new AvoidanceAgent2D(7f, 90f), default(AvoidanceVelocity2D)));
        }

        float closest = float.PositiveInfinity, toWall = float.PositiveInfinity;
        for (var tick = 0; tick < 2400 && !crowd.TrueForAll(e => h.World.Read<PathAgent2D>(e).State == PathAgentState.Arrived); tick++)
        {
            h.Run(1);
            var at = crowd.ConvertAll(e => At(h.Tree, e));
            for (var i = 0; i < at.Count; i++)
            {
                for (var j = i + 1; j < at.Count; j++)
                    closest = MathF.Min(closest, Vector2.Distance(at[i], at[j]));
                toWall = MathF.Min(toWall, Vector2.Distance(at[i], Vector2.Clamp(at[i], new Vector2(240, 0), new Vector2(272, 96))));
                toWall = MathF.Min(toWall, Vector2.Distance(at[i], Vector2.Clamp(at[i], new Vector2(240, 160), new Vector2(272, 256))));
            }
        }

        Assert.All(crowd, e => Assert.Equal(PathAgentState.Arrived, h.World.Read<PathAgent2D>(e).State));
        Assert.True(closest >= 13.5f, $"closest pair {closest}");
        Assert.True(toWall >= 6.5f, $"closest to a wall {toWall}");
    }

    [Fact]
    public void AnAttachedEntityAvoidsFromWhereItIsInTheWorld()
    {
        using var h = new NavigationHarness(physics: false);
        var world = h.Tree.World;
        var ship = world.Spawn(new LocalTransform2D(new Vector2(1000, 0)), default(GlobalTransform2D));
        var sailor = world.Spawn(LocalTransform2D.Identity, default(GlobalTransform2D), new Parent(ship),
            new AvoidanceAgent2D(10f, Speed), new AvoidanceVelocity2D { Preferred = new Vector2(Speed, 0) });
        world.Spawn(new LocalTransform2D(new Vector2(1040, 0)), new AvoidanceObstacle2D(10f));
        h.Run(2);
        Assert.True(world.Read<AvoidanceVelocity2D>(sailor).Safe.X < Speed * 0.9f);
    }

    [Fact]
    public void ACrowdIsTheSameOnAnyNumberOfWorkers()
    {
        static List<Vector2> Run(int workers)
        {
            using var scheduler = new JobScheduler(workers, "Avoidance test");
            using var h = new NavigationHarness(physics: false);
            h.Map.Avoidance.Scheduler = scheduler;
            var entities = Ring(h, 500);
            h.Run(300);
            return entities.ConvertAll(e => At(h.Tree, e));
        }

        var alone = Run(0);
        Assert.Equal(alone, Run(1));
        Assert.Equal(alone, Run(5));
    }

    [Fact]
    public void ASteadyCrowdAllocatesNothing()
    {
        using var h = new NavigationHarness(physics: false);
        Ring(h, 500);
        h.Run(300);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => h.Run(30)));
    }
}

internal struct Goal
{
    public Vector2 Value;
}

internal static partial class EntityWalkSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Walk(ref LocalTransform2D transform, ref AvoidanceVelocity2D velocity, in Goal goal, Res<ScheduleTime> time)
    {
        transform.Translation += velocity.Safe * time.Value.Delta;
        var to = goal.Value - transform.Translation;
        var speed = MathF.Min(100f, to.Length() / time.Value.Delta);
        velocity.Preferred = speed > 0.01f ? Vector2.Normalize(to) * speed : Vector2.Zero;
    }
}

internal static partial class CrowdSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Follow(ref LocalTransform2D transform, ref AvoidanceVelocity2D velocity, in PathAgent2D agent, Res<ScheduleTime> time)
    {
        transform.Translation += velocity.Safe * time.Value.Delta;
        var to = agent.State == PathAgentState.Following ? agent.Next - transform.Translation : Vector2.Zero;
        var distance = to.Length();
        velocity.Preferred = distance < 0.01f ? Vector2.Zero : to / distance * MathF.Min(90f, distance / time.Value.Delta);
    }
}
