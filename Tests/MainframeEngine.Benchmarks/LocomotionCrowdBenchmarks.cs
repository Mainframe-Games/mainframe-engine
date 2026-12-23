using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The walking itself (#367): 1 000 skeleton characters whose bodies are plain nodes the benchmark moves round a square, so a
/// frame is the gait, the feet and their ground probes, the poses and the bones' matrices, without a character controller.
/// <see cref="ProceduralLocomotionBenchmarks"/> has the whole frame of driven capsules. No camera: every walker at full detail.
/// </summary>
[MemoryDiagnoser]
public class LocomotionCrowdBenchmarks
{
    private const int Characters = 1000;

    private SceneTree _tree = null!;
    private Node3D[] _bodies = [];
    private int _frame;
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [GlobalSetup]
    public void Setup()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MultiThreaded = false }));
        _tree = new SceneTree(servers);
        var scene = new Node3D { Name = "Crowd" };
        var floor = new StaticBody3D { Name = "Floor", Position = new Vector3(0, -0.5f, 0) };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(200, 1, 200) } });
        scene.AddChild(floor);
        _bodies = new Node3D[Characters];
        for (var i = 0; i < Characters; i++)
        {
            _bodies[i] = new Node3D { Name = $"Walker{i}", Position = new Vector3(i % 32 * 4f - 62f, 0, i / 32 * 4f - 62f) };
            _bodies[i].AddChild(ProceduralLocomotionBenchmarks.Humanoid());
            _bodies[i].AddChild(new ProceduralLocomotion3D { Name = "Locomotion", Skeleton = "../Skeleton" });
            scene.AddChild(_bodies[i]);
        }

        _tree.ChangeScene(scene);
        for (var i = 0; i < 240; i++)
            Frame1k();
    }

    /// <summary>One frame at a walk (1.3 m/s), a corner every two seconds.</summary>
    [Benchmark]
    public void Frame1k()
    {
        var angle = _frame / 120 % 4 * MathF.PI / 2f;
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);
        var by = Vector3.Transform(Vector3.UnitZ, turned) * (1.3f / 60f);
        var turn = _frame++ % 120 == 0;
        foreach (var body in _bodies)
        {
            body.Position += by;
            if (turn)
                body.Rotation = turned;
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
