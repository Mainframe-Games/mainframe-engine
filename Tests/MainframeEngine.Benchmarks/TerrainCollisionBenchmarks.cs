using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// A terrain as large as the Forest's comes into the tree (524 288 triangles in 64 chunks): from its bodies entering to the end of the first
/// physics step (#394; goal 0.5 s). The main thread does nothing else meanwhile, so this is the longest a game can wait for it.
/// </summary>
[MemoryDiagnoser]
public class TerrainCollisionBenchmarks
{
    private const int Side = 8;
    private const int Quads = 64;
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };
    private Vector3[] _faces = null!;

    [GlobalSetup]
    public void Setup()
    {
        var corners = new Vector3[Quads * Quads * 6];
        var k = 0;
        for (var z = 0; z < Quads; z++)
            for (var x = 0; x < Quads; x++)
            {
                corners[k++] = At(x, z);
                corners[k++] = At(x, z + 1);
                corners[k++] = At(x + 1, z);
                corners[k++] = At(x + 1, z);
                corners[k++] = At(x, z + 1);
                corners[k++] = At(x + 1, z + 1);
            }

        _faces = corners;
        static Vector3 At(int x, int z) => new(x, 4f * MathF.Sin(x * 0.05f) * MathF.Cos(z * 0.07f), z);
    }

    [Benchmark]
    public int EnterAndStep()
    {
        var server = new PhysicsServer3D();
        var servers = new ServerRegistry();
        servers.Register(server);
        var tree = new SceneTree(servers);
        var ground = new Node3D { Name = "Ground" };
        for (var i = 0; i < Side * Side; i++)
        {
            var body = new StaticBody3D { Position = new Vector3(i % Side, 0, i / Side) * Quads };
            body.AddChild(new CollisionShape3D { Shape = new ConcavePolygonShape3D { Faces = _faces } });
            ground.AddChild(body);
        }

        tree.ChangeScene(ground);
        tree.Tick(_step);
        var bodies = ground.ChildCount;
        tree.Shutdown();
        servers.Dispose();
        return bodies;
    }
}
