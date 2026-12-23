using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Transform propagation in the ECS (docs/engine/transforms.md, issue #364) at 0 and the default worker count, 100,000 entities:
/// all of them moved, without parents and as 1,000 trees of a root, 9 branches and 90 leaves; one tree of them moved; nothing
/// moved; and the index built again because an entity was attached. All 0 B.
/// </summary>
[MemoryDiagnoser]
public class TransformBenchmarks : IDisposable
{
    private readonly List<Entity> _roots = [];
    private JobScheduler _jobs = null!;
    private World _flat = null!;
    private World _trees = null!;
    private Query _flatLocals = null!;
    private Query _rootLocals = null!;
    private Entity _leaf;
    private float _offset;

    [Params(0, -1)] // -1: the default count
    public int Workers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _jobs = new JobScheduler(Workers < 0 ? JobScheduler.DefaultWorkerCount : Workers, "Benchmark job worker");
        _flat = new World();
        _trees = new World();
        _flatLocals = _flat.Query<LocalTransform>();
        _rootLocals = _trees.QueryBuilder().With<LocalTransform>().Without<Parent>().Build();
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
        for (var i = 0; i < 100_000; i++)
            _flat.Spawn(new LocalTransform(new Vector3(i, 0, 0), turned), default(GlobalTransform));
        for (var r = 0; r < 1000; r++)
        {
            var root = _trees.Spawn(new LocalTransform(new Vector3(r, 0, 0), turned), default(GlobalTransform));
            _roots.Add(root);
            for (var b = 0; b < 9; b++)
            {
                var branch = _trees.Spawn(new LocalTransform(new Vector3(0, b, 0), turned), default(GlobalTransform), new Parent(root));
                for (var l = 0; l < 10; l++)
                    _leaf = _trees.Spawn(new LocalTransform(new Vector3(0, 0, l), turned), default(GlobalTransform), new Parent(branch));
            }
        }

        for (var i = 0; i < 10; i++)
        {
            AllMovedFlat();
            AllMovedTrees();
            OneTreeMoved();
            NothingMoved();
            Attached();
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _jobs?.Dispose();
        _flat?.Dispose();
        _trees?.Dispose();
        GC.SuppressFinalize(this);
    }

    // Includes writing the 100,000 local transforms, on this thread.
    [Benchmark(Description = "100k moved, no parents")]
    public void AllMovedFlat()
    {
        Move(_flatLocals);
        _flat.PropagateTransforms(_jobs);
    }

    // The roots move, and with them everything.
    [Benchmark(Description = "100k moved, 1000 trees of 3 levels")]
    public void AllMovedTrees()
    {
        Move(_rootLocals);
        _trees.PropagateTransforms(_jobs);
    }

    [Benchmark(Description = "1 of 1000 trees moved")]
    public void OneTreeMoved()
    {
        _trees.Get<LocalTransform>(_roots[500]).Translation.X = ++_offset;
        _trees.PropagateTransforms(_jobs);
    }

    [Benchmark(Description = "100k, nothing moved")]
    public void NothingMoved() => _trees.PropagateTransforms(_jobs);

    [Benchmark(Description = "One of 100k attached elsewhere")]
    public void Attached()
    {
        _trees.Get<Parent>(_leaf).Value = _roots[(int)(++_offset) % 100];
        _trees.PropagateTransforms(_jobs);
    }

    private static void Move(Query locals)
    {
        foreach (var chunk in locals)
        {
            foreach (ref var local in chunk.Column<LocalTransform>())
                local.Translation.X += 0.25f;
        }
    }
}
