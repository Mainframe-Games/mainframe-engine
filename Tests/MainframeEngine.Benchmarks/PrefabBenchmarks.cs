using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// 100,000 entities with transforms from a prefab (docs/engine/ecs.md#prefabs, issue #440, target 2 ms): 1,000 copies of a tree of 100,
/// one copy of a part of a level that has them all, and 100,000 copies of one entity. Each also
/// empties the world again, which is part of its time.
/// </summary>
[MemoryDiagnoser]
public class PrefabBenchmarks : IDisposable
{
    private readonly LocalTransform[] _places = new LocalTransform[100_000];
    private World _world = null!;
    private Query _all = null!;
    private Prefab _tree = null!;
    private Prefab _level = null!;
    private Prefab _single = null!;

    [GlobalSetup]
    public void Setup()
    {
        Array.Fill(_places, LocalTransform.Identity);
        using var source = new World();
        _single = Prefab.Capture(source, source.Spawn(LocalTransform.Identity, default(GlobalTransform), default(WorldCell)));
        var root = source.Spawn(LocalTransform.Identity, default(GlobalTransform), default(WorldCell));
        for (var b = 0; b < 9; b++)
        {
            var branch = source.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), default(WorldCell), new Parent(root));
            for (var l = 0; l < 10; l++)
                source.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), default(WorldCell), new Parent(branch));
        }

        _tree = Prefab.Capture(source, root);
        using var level = new World();
        level.Spawn(_tree, _places.AsSpan(0, 1000));
        _level = Prefab.Capture(level);
        _world = new World();
        _all = _world.QueryBuilder().Build();
        for (var i = 0; i < 3; i++)
        {
            Trees();
            Level();
            Singles();
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _world?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Description = "1,000 copies of 100")]
    public void Trees()
    {
        _world.Spawn(_tree, _places.AsSpan(0, 1000));
        _world.Despawn(_all);
    }

    [Benchmark(Description = "One copy of 100,000")]
    public void Level()
    {
        _world.Spawn(_level, new WorldCell(5, 0, 0));
        _world.Despawn(_all);
    }

    [Benchmark(Description = "100,000 copies of 1")]
    public void Singles()
    {
        _world.Spawn(_single, _places);
        _world.Despawn(_all);
    }
}
