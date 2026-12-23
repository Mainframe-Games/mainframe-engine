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
