using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The walking itself (#367): 1 000 skeleton characters that are plain entities the benchmark moves round a square, so a
/// frame is the gait, the feet and their ground probes, the poses and the bones' matrices, without a character controller.
/// <see cref="ProceduralLocomotionBenchmarks"/> has the whole frame of driven capsules. No camera: every walker at full detail.
/// </summary>
[MemoryDiagnoser]
public class LocomotionCrowdBenchmarks
{
    private const int Characters = 1000;

    private SceneTree _tree = null!;
    private Entity[] _entities = [];
    private int _frame;
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [GlobalSetup]
    public void SetupEntities()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _tree = new SceneTree(servers);
        _tree.World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(200, 1, 200) }));
        var rig = ResourceHandle.Of(ProceduralLocomotionBenchmarks.Humanoid());
        _entities = new Entity[Characters];
        for (var i = 0; i < Characters; i++)
        {
            _entities[i] = _tree.World.Spawn(new LocalTransform(new Vector3(i % 32 * 4f - 62f, 0, i / 32 * 4f - 62f)), default(GlobalTransform), new Skeleton(rig));
            _tree.World.Add(_entities[i], new Walker());
        }

        for (var i = 0; i < 240; i++)
            EntityFrame1k();
    }

    /// <summary>One frame at a walk (1.3 m/s), a corner every two seconds (#377).</summary>
    [Benchmark]
    public void EntityFrame1k()
    {
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _frame++ / 120 % 4 * MathF.PI / 2f);
        var by = Vector3.Transform(Vector3.UnitZ, turned) * (1.3f / 60f);
        foreach (var entity in _entities)
        {
            ref var place = ref _tree.World.Get<LocalTransform>(entity);
            place.Translation += by;
            place.Rotation = turned;
        }

        _tree.Tick(_step);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }
}
