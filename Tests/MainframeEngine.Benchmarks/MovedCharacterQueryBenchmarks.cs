using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// 1 000 characters that each move and then look at the ground, one after another, and the step that carries them there: what a
/// crowd's own logic does in a frame. A query must not cost more for the characters that moved before it.
/// </summary>
[MemoryDiagnoser]
public class MovedCharacterQueryBenchmarks
{
    private const int Characters = 1000;

    private SceneTree _tree = null!;
    private CharacterBody3D[] _bodies = [];
    private PhysicsDirectSpaceState3D _query = null!;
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
        var capsule = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
        _bodies = new CharacterBody3D[Characters];
        for (var i = 0; i < Characters; i++)
        {
            _bodies[i] = new CharacterBody3D { Name = $"C{i}", Position = new Vector3(i % 32 * 4f - 62f, 1f, i / 32 * 4f - 62f) };
            _bodies[i].AddChild(new CollisionShape3D { Shape = capsule });
            scene.AddChild(_bodies[i]);
        }

        _tree.ChangeScene(scene);
        _query = _tree.Root.World3D.DirectSpaceState;
        for (var i = 0; i < 60; i++)
            MoveAndLook1k();
    }

    [Benchmark]
    public int MoveAndLook1k()
    {
        var by = new Vector3(_frame++ % 2 == 0 ? 0.05f : -0.05f, 0f, 0f);
        var hits = 0;
        foreach (var body in _bodies)
        {
            body.Position += by;
            var at = body.Position;
            if (_query.RayCast(at, at - Vector3.UnitY * 2f, out _, exclude: body))
                hits++;
        }

        _tree.Tick(_step);
        return hits;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }
}
