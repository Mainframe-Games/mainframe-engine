using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

internal struct BenchDrift
{
    public Vector3 Velocity;
}

internal static partial class BenchTreeSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Move(ref LocalTransform transform, in BenchDrift drift, Res<ScheduleTime> time) =>
        transform.Translation += drift.Velocity * time.Value.Delta;
}

/// <summary>A whole frame over 10 000 entities, and saving + loading a scene of 1 000.</summary>
[MemoryDiagnoser]
public class SceneTreeBenchmarks : IDisposable
{
    private SceneTree _tree = null!;
    private World _scene = null!;
    private GameTime _time = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [GlobalSetup]
    public void Setup()
    {
        // 100 that move, with 99 under each.
        _tree = new SceneTree();
        BenchTreeSystems.AddSystems(_tree.Schedules);
        for (var b = 0; b < 100; b++)
        {
            var branch = _tree.World.Spawn(new LocalTransform(new Vector3(b, 0, 0)), default(GlobalTransform), new BenchDrift { Velocity = Vector3.UnitY });
            for (var l = 0; l < 99; l++)
                _tree.World.Spawn(new LocalTransform(new Vector3(0, l, 0)), default(GlobalTransform), new Parent(branch));
        }

        for (var i = 0; i < 10; i++)
            _tree.Tick(_time);

        _scene = new World();

        // A scene of 1 000 entities: 10 groups of 99 with a place under each.
        for (var b = 0; b < 10; b++)
        {
            var group = _scene.Spawn(new LocalTransform(new Vector3(b, 0, 0)), default(GlobalTransform));
            for (var l = 0; l < 99; l++)
                _scene.Spawn(new LocalTransform(new Vector3(l, b, 0), Quaternion.CreateFromYawPitchRoll(l, 0, 0)), default(GlobalTransform), new Parent(group));
        }
    }

    /// <summary>One full tick (physics step, systems, transforms, servers) over 10 000 entities of which a hundred move the others.</summary>
    [Benchmark]
    public void Tick10kEntities() => _tree.Tick(_time);

    /// <summary>A scene of 1 000 entities to JSON, read again and spawned.</summary>
    [Benchmark]
    public int SceneSaveLoadRoundTrip1k()
    {
        using var copy = new World();
        return EntityScene.Parse(EntityScene.FromWorld(_scene).ToJson()).Spawn(copy).All.Length;
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _scene.Dispose();
        GC.SuppressFinalize(this);
    }
}
