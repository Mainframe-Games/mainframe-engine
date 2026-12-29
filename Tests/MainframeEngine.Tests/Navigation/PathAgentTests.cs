using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>#369: entities with a <see cref="PathAgent2D"/> find their way, the same on any number of workers.</summary>
public sealed class PathAgentTests
{
    // 40 × 20 cells of 32 px, a wall at x = 20 that is open at the bottom, and a door in it.
    private static NavigationGridData Hall(NavigationHarness h, bool doorOpen = false)
    {
        h.Cells(40, 20, 32f, out var grid);
        for (var y = 0; y < 18; y++)
            grid.SetCellSolid(new Vector2I(20, y), true);
        if (doorOpen)
            grid.SetCellSolid(new Vector2I(20, 2), false);
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        h.Run(1);
        return grid;
    }

    private static Entity Spawn(NavigationHarness h, Vector2 from, Vector2 to) => h.Tree.World.Spawn(new LocalTransform2D(from), new PathAgent2D(to));

    private static PathAgent2D Agent(NavigationHarness h, Entity entity) => h.Tree.World.Read<PathAgent2D>(entity);

    private static Vector2 At(NavigationHarness h, Entity entity) => h.Tree.World.Read<LocalTransform2D>(entity).Translation;

    [Fact]
    public void AnEntityGoesRoundTheWallAndArrives()
    {
        using var h = new NavigationHarness(physics: false);
        Hall(h);
        Vector2 from = new(100, 80), to = new(1100, 80);
        var entity = Spawn(h, from, to);
        h.Run(1);
        var agent = Agent(h, entity);
        Assert.Equal(PathAgentState.Following, agent.State);
        var path = h.Navigation.PathOf(agent)!;
        Assert.Equal((from, to), (path.Points[0], path.Points[^1]));
        Assert.Contains(path.Points.ToArray(), p => p.Y > 18 * 32);
        Assert.Equal(agent.Next, path.Points[agent.PathIndex]);

        var lowest = 0f;
        for (var i = 0; i < 900; i++)
        {
            h.Run(1);
            lowest = MathF.Max(lowest, At(h, entity).Y);
        }

        Assert.Equal(PathAgentState.Arrived, Agent(h, entity).State);
        Assert.True(lowest > 18 * 32, $"no lower than {lowest}");
        Assert.True(Vector2.Distance(At(h, entity), to) < 10f, $"{At(h, entity)}");
        Assert.Equal(At(h, entity), Agent(h, entity).Next);
    }

    [Fact]
    public void AnAgentThatIsAttachedStartsFromWhereItIsInItsFirstStep()
    {
        using var h = new NavigationHarness(physics: false);
        Hall(h);
        var world = h.Tree.World;
        var group = world.Spawn(new LocalTransform2D(new Vector2(100, 0)));
        var entity = world.Spawn(new LocalTransform2D(new Vector2(0, 80)), new Parent(group), new PathAgent2D(new Vector2(400, 80)));
        h.Run(1); // the step is before the transforms of the frame are worked out
        Assert.Equal(new Vector2(100, 80), h.Navigation.PathOf(Agent(h, entity))!.Points[0]);
    }

    [Fact]
    public void AMapChangeFindsANewPathUntilTheAgentHasArrived()
    {
        using var h = new NavigationHarness(physics: false);
        var grid = Hall(h);
        var entity = Spawn(h, new Vector2(600, 80), new Vector2(800, 80));
        h.Run(2);
        Assert.Contains(h.Navigation.PathOf(Agent(h, entity))!.Points.ToArray(), p => p.Y > 500); // round the bottom
        grid.SetCellSolid(new Vector2I(20, 2), false);
        h.Run(2);
        Assert.DoesNotContain(h.Navigation.PathOf(Agent(h, entity))!.Points.ToArray(), p => p.Y > 200); // through the door
        h.Run(200);
        Assert.Equal(PathAgentState.Arrived, Agent(h, entity).State);

        var iteration = h.Navigation.PathOf(Agent(h, entity))!.MapIteration;
        grid.SetCellSolid(new Vector2I(20, 2), true);
        h.Run(2);
        Assert.Equal(iteration, h.Navigation.PathOf(Agent(h, entity))!.MapIteration);
        h.Tree.World.Get<PathAgent2D>(entity).Target = new Vector2(100, 80);
        h.Run(2);
        Assert.Equal(PathAgentState.Following, Agent(h, entity).State);
    }

    [Fact]
    public void ASmallMoveOfTheTargetKeepsThePathAndAPushFindsANewOne()
    {
        using var h = new NavigationHarness(physics: false);
        Hall(h);
        var world = h.Tree.World;
        var entity = world.Spawn(new LocalTransform2D(new Vector2(100, 80)), new PathAgent2D(new Vector2(1100, 80)) { TargetRepathDistance = 50f });
        h.Run(10);
        var end = h.Navigation.PathOf(Agent(h, entity))!.Points[^1];
        world.Get<PathAgent2D>(entity).Target += new Vector2(0, 40);
        h.Run(2);
        Assert.Equal(end, h.Navigation.PathOf(Agent(h, entity))!.Points[^1]);
        world.Get<PathAgent2D>(entity).Target += new Vector2(0, 40);
        h.Run(2);
        Assert.NotEqual(end, h.Navigation.PathOf(Agent(h, entity))!.Points[^1]);

        world.Get<LocalTransform2D>(entity).Translation = new Vector2(80, 580);
        h.Run(1);
        Assert.True(Vector2.Distance(h.Navigation.PathOf(Agent(h, entity))!.Points[0], new Vector2(80, 580)) < 32f);
    }

    [Fact]
    public void AnUnreachableTargetEndsAsNearAsThePathGoesAndNoMapGivesNoPath()
    {
        using var h = new NavigationHarness(physics: false);
        var lost = Spawn(h, new Vector2(100, 80), new Vector2(1100, 80));
        h.Run(2);
        Assert.Equal(PathAgentState.NoPath, Agent(h, lost).State);
        Assert.Equal(new Vector2(100, 80), Agent(h, lost).Next);

        var grid = Hall(h);
        for (var y = 18; y < 20; y++)
            grid.SetCellSolid(new Vector2I(20, y), true);
        h.Run(600);
        Assert.Equal(PathAgentState.Ended, Agent(h, lost).State);
        Assert.InRange(At(h, lost).X, 500f, 640f);
    }

    [Fact]
    public void PathsGoBackWhenTheirEntityStopsOrIsGoneAndACopyGetsItsOwn()
    {
        using var h = new NavigationHarness(physics: false);
        Hall(h);
        var world = h.Tree.World;
        var first = Spawn(h, new Vector2(100, 80), new Vector2(1100, 80));
        h.Run(2);
        var copy = world.Spawn(world.Read<LocalTransform2D>(first), Agent(h, first));
        h.Run(1);
        Assert.Equal(2, h.Navigation.PathAgents.PathsInUse);
        Assert.NotSame(h.Navigation.PathOf(Agent(h, first)), h.Navigation.PathOf(Agent(h, copy)));

        world.Get<PathAgent2D>(first).Active = false;
        h.Run(1);
        Assert.Equal(PathAgentState.Idle, Agent(h, first).State);
        Assert.Null(h.Navigation.PathOf(Agent(h, first)));
        Assert.Equal(1, h.Navigation.PathAgents.PathsInUse);
        world.Despawn(copy);
        h.Run(1);
        Assert.Equal(0, h.Navigation.PathAgents.PathsInUse);
    }

    // 600 agents in a maze of pillars, half with a goal that moves on.
    private static List<Entity> Crowd(NavigationHarness h)
    {
        h.Cells(64, 64, 32f, out var grid);
        for (var y = 2; y < 64; y += 4)
            for (var x = 2 + y % 3; x < 64; x += 5)
                grid.SetCellSolid(new Vector2I(x, y), true);
        PathWalkSystems.AddSystems(h.Tree.Schedules);
        var entities = new List<Entity>();
        for (var i = 0; i < 600; i++)
            entities.Add(Spawn(h, new Vector2(16 + i % 32 * 64, 16 + i / 32 * 100), new Vector2(2030 - i % 25 * 64, 2030 - i / 25 * 70)));
        return entities;
    }

    [Fact]
    public void ACrowdIsTheSameOnAnyNumberOfWorkers()
    {
        static List<Vector2> Run(int workers)
        {
            using var scheduler = new JobScheduler(workers, "Path agent test");
            using var h = new NavigationHarness(physics: false);
            h.Navigation.PathAgents.Scheduler = scheduler;
            var entities = Crowd(h);
            h.Run(200);
            return entities.ConvertAll(e => At(h, e));
        }

        var alone = Run(0);
        Assert.Equal(alone, Run(1));
        Assert.Equal(alone, Run(5));
    }

    [Fact]
    public void FindingAndFollowingPathsAllocatesNothing()
    {
        using var h = new NavigationHarness(physics: false);
        var entities = Crowd(h);
        var flip = false;
        void Retarget()
        {
            flip = !flip;
            foreach (var entity in entities)
                h.Tree.World.Get<PathAgent2D>(entity).Target += new Vector2(flip ? -100 : 100, 0);
            h.Run(5);
        }

        for (var i = 0; i < 20; i++)
            Retarget();
        Assert.Equal(0, AllocationGate.SmallestWindow(Retarget));
    }
}

internal static partial class PathWalkSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Walk(ref LocalTransform2D transform, in PathAgent2D agent, Res<ScheduleTime> time)
    {
        if (agent.State == PathAgentState.Following)
            transform.Translation = transform.Translation.MoveToward(agent.Next, 240f * (float)time.Value.Delta);
    }

    [System(Schedule.FixedUpdate)]
    private static void Walk3D(ref LocalTransform transform, in PathAgent3D agent, Res<ScheduleTime> time)
    {
        var to = agent.Next - transform.Translation;
        var step = 4f * (float)time.Value.Delta;
        if (agent.State == PathAgentState.Following)
            transform.Translation = to.Length() <= step ? agent.Next : transform.Translation + Vector3.Normalize(to) * step;
    }
}
