using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

internal struct BenchPosition
{
    public Vector3 Value;
}

internal struct BenchVelocity
{
    public Vector3 Value;
}

internal struct BenchLife
{
    public int Frames;
}

internal static partial class BenchSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Integrate(ref BenchPosition position, in BenchVelocity velocity) => position.Value += velocity.Value * (1f / 60f);

    [System]
    private static void Spawn(Commands commands)
    {
        for (var i = 0; i < 1000; i++)
            commands.Spawn(new BenchLife { Frames = 1 });
    }

    [System]
    [After(typeof(BenchSystems), nameof(Spawn))]
    private static void Reap(Entity entity, ref BenchLife life, Commands commands)
    {
        if (--life.Frames <= 0)
            commands.Despawn(entity);
    }
}

/// <summary>
/// The ECS (docs/engine/ecs.md), through generated systems at 0 and the default worker count: one system over 100,000
/// entities, 1,000 entities spawned and despawned through commands, and the cost of a schedule of 40 systems with one
/// entity each. All 0 B.
/// </summary>
[MemoryDiagnoser]
public class EcsBenchmarks : IDisposable
{
    private JobScheduler _jobs = null!;
    private World _world = null!;
    private Schedules _schedules = null!;

    [Params(0, -1)] // -1: the default count
    public int Workers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _jobs = new JobScheduler(Workers < 0 ? JobScheduler.DefaultWorkerCount : Workers, "Benchmark job worker");
        _world = new World();
        for (var i = 0; i < 100_000; i++)
            _world.Spawn(new BenchPosition(), new BenchVelocity { Value = Vector3.One });
        _schedules = new Schedules(_world, _jobs);
        BenchSystems.AddSystems(_schedules);
        for (var i = 0; i < 40; i++)
            _schedules.Add(new Empty(i));

        // Everything has its working size: chunks, command buffers, the job table.
        for (var i = 0; i < 10; i++)
        {
            Integrate();
            SpawnAndDespawn();
            FortySystems();
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _jobs?.Dispose();
        _world?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Description = "One system, 100k entities")]
    public void Integrate() => _schedules.Run(Schedule.FixedUpdate);

    [Benchmark(Description = "Spawn + despawn 1000 through commands")]
    public void SpawnAndDespawn() => _schedules.Run(Schedule.Update);

    [Benchmark(Description = "Schedule of 40 systems")]
    public void FortySystems() => _schedules.Run(Schedule.PostUpdate);

    /// <summary>Ten chains side by side, each system after the one ten before it.</summary>
    private sealed class Empty(int index) : EcsSystem
    {
        public override string Name { get; } = $"Empty {index:00}";

        public override Schedule Schedule => Schedule.PostUpdate;

        protected override void Describe(SystemAccess access)
        {
            if (index >= 10)
                access.RunsAfter($"Empty {index - 10:00}");
        }

        protected override void Execute(ChunkView chunk)
        {
        }
    }
}
