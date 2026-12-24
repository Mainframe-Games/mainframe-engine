using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Navigation avoidance (G3.7): one fixed step of RVO2's circle scenario — agents on a 400 px circle walking to the
/// opposite point and back for ever, through four polygon pillars — with 64 and 256 agents (ORCA, the neighbour grid,
/// obstacle edges). No paths: avoidance alone. The 2,560 are ten such circles
/// of 256 side by side on one map. 0 B.
/// </summary>
[MemoryDiagnoser]
public class AvoidanceBenchmarks : IDisposable
{
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };
    private SceneTree _tree64 = null!;
    private SceneTree _tree256 = null!;
    private SceneTree _tree2560 = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tree64 = Circles(1, 64);
        _tree256 = Circles(1, 256);
        _tree2560 = Circles(10, 256);
    }

    [Benchmark]
    public void Avoid64AgentsTick() => _tree64.Tick(_step);

    [Benchmark]
    public void Avoid256AgentsTick() => _tree256.Tick(_step);

    [Benchmark]
    public void Avoid2560EntitiesTick() => _tree2560.Tick(_step);

    private SceneTree Circles(int circles, int count)
    {
        var servers = new ServerRegistry();
        servers.Register(new NavigationServer2D());
        var tree = new SceneTree(servers);
        var pillar = ResourceHandle.Of(new NavigationPolygon { Outlines = [[new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)]] });
        CrowdSystems.AddSystems(tree.Schedules);
        for (var c = 0; c < circles; c++)
        {
            var center = new Vector2(c % 4, c / 4) * 1000f;
            for (var i = 0; i < 4; i++)
            {
                var angle = i * MathF.Tau / 4f + 0.4f;
                tree.World.Spawn(new LocalTransform2D(center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 120f), new AvoidanceObstacle2D { Outline = pillar });
            }

            for (var i = 0; i < count; i++)
            {
                var angle = i * MathF.Tau / count;
                var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 400f;
                tree.World.Spawn(new LocalTransform2D(center + offset), new AvoidanceAgent2D(4f, 120f) { NeighborDistance = 60f },
                    default(AvoidanceVelocity2D), new Walk { Goal = center - offset, Next = center + offset });
            }
        }

        for (var i = 0; i < 600; i++)
            tree.Tick(_step); // into the steady crossing traffic; buffers at their size
        return tree;
    }

    public void Dispose()
    {
        foreach (var tree in new[] { _tree64, _tree256, _tree2560 })
        {
            tree?.Shutdown();
            tree?.Servers.Dispose();
        }

        GC.SuppressFinalize(this);
    }
}

/// <summary>Where an entity of <see cref="AvoidanceBenchmarks"/> walks to, and then back.</summary>
internal struct Walk
{
    public Vector2 Goal;
    public Vector2 Next;
}

internal static partial class CrowdSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Steer(ref LocalTransform2D transform, ref AvoidanceVelocity2D velocity, ref Walk walk, Res<ScheduleTime> time)
    {
        transform.Translation += velocity.Safe * time.Value.Delta;
        var to = walk.Goal - transform.Translation;
        if (to.LengthSquared() < 25f)
            (walk.Goal, walk.Next) = (walk.Next, walk.Goal);
        velocity.Preferred = to.LengthSquared() > 1e-4f ? Vector2.Normalize(to) * 120f : Vector2.Zero;
    }
}
