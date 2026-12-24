using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>
/// <b>0 bytes</b> with everything at once: 64 agents on a 128 × 128 grid that follow targets which move, and avoid each other and obstacles that move, a door
/// that has them all look for new paths, and the debug draw. Also for grid queries with and without jump point search.
/// </summary>
public sealed class NavigationAllocationTests
{
    private const int Size = 128;

    [Fact]
    public void SixtyFourAgentsThatAvoidWithEditsAndTheDebugDrawAllocateNothing()
    {
        using var h = new NavigationHarness(physics: false);
        using var alone = new JobScheduler(0, "Navigation test");
        h.Navigation.PathAgents.Scheduler = alone; // the paths of other tests are not looked for on this thread
        h.Navigation.DebugDrawEnabled = true;
        h.Cells(Size, Size, 16f, out var cells);
        // Walls every 16 columns with two gaps each, and a few rooms: paths of 100–300 cells.
        for (var x = 16; x < Size; x += 16)
            for (var y = 0; y < Size; y++)
                if (y % 64 is not (8 or 9 or 40 or 41))
                    cells.SetCellSolid(new Vector2I(x, (y + x) % Size), true);
        for (var i = 0; i < 12; i++)
            for (var x = 0; x < 6; x++)
                cells.SetCellWeight(new Vector2I(4 + i * 10, 60 + x), 3f);

        CrowdSystems.AddSystems(h.Tree.Schedules);
        var agents = new Entity[64];
        for (var i = 0; i < agents.Length; i++)
        {
            agents[i] = h.World.Spawn(new LocalTransform2D(new Vector2(8 + i % 8 * 16 * 15 % (Size * 16), 8 + i / 8 * 250)), new PathAgent2D { TargetRepathDistance = 160f },
                new AvoidanceAgent2D(6f, 300f), default(AvoidanceVelocity2D));
        }

        var movers = new Entity[4];
        for (var i = 0; i < movers.Length; i++)
            movers[i] = h.World.Spawn(LocalTransform2D.Identity, new AvoidanceObstacle2D(12f));
        var outline = new NavigationPolygon { Outlines = [[new(-30, -10), new(30, -10), new(30, 10), new(-30, 10)]] };
        var slider = h.World.Spawn(LocalTransform2D.Identity, new AvoidanceObstacle2D { Outline = ResourceHandle.Of(outline) });

        var tick = 0;
        void Tick()
        {
            for (var i = 0; i < agents.Length; i++)
                h.World.Get<PathAgent2D>(agents[i]).Target = new Vector2(1024) + Round((tick % 300) / 300f * MathF.Tau + i) * (300f + i * 9f);
            for (var i = 0; i < movers.Length; i++)
                h.World.Get<LocalTransform2D>(movers[i]).Translation = new Vector2(1024) + Round(tick / 120f * MathF.Tau + i * 1.5f) * 400f;
            h.World.Get<LocalTransform2D>(slider).Translation = new Vector2(1024 + MathF.Abs(tick % 200 - 100) * 2f, 1024);
            for (var y = 0; y < 4 && tick % 30 == 0; y++)
                cells.SetCellSolid(new Vector2I(64, 30 + y), tick / 30 % 2 == 0);
            h.Run(1);
            h.Tree.Root.DebugLines.Clear(); // the renderer's job
            tick++;
        }

        for (var i = 0; i < 900; i++)
            Tick(); // avoidance moves them off the cycle of 300 ticks, so paths keep growing for longer
        Assert.Equal(0, h.Tree.Root.DebugLines.DroppedLines);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 300; i++)
                Tick();
        }));
        Assert.Equal((68, 4), (h.Map.Avoidance.BodyCount, h.Map.Avoidance.VertexCount));
        Assert.Contains(agents, a => h.Navigation.PathOf(h.World.Read<PathAgent2D>(a))?.Count > 2);
        Assert.Contains(agents, a => h.World.Read<AvoidanceVelocity2D>(a).Safe != Vector2.Zero);

        static Vector2 Round(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    }

    [Fact]
    public void GridQueriesAllocateNothing()
    {
        var grid = AStarGridOptimalityTests.Maze();
        Span<Vector2I> ids = stackalloc Vector2I[512];
        Span<Vector2> points = stackalloc Vector2[512];
        void Queries(Span<Vector2I> ids, Span<Vector2> points)
        {
            for (var i = 0; i < 20; i++)
            {
                grid.JumpingEnabled = i % 2 == 0;
                grid.GetIdPath(new Vector2I(1, 1), new Vector2I(29, 19), ids, out _);
                grid.GetPointPath(new Vector2I(29, 1), new Vector2I(1, 19), points, out _, allowPartialPath: true);
            }
        }

        Queries(ids, points); // warm-up: every path (A*, JPS, points) runs once before the gate
        var idArray = new Vector2I[512];
        var pointArray = new Vector2[512];
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Queries(idArray, pointArray)));
    }
}
