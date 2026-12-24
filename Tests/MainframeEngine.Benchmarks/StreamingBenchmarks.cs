using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>What a frame spends on a cell of 10,000 entities that comes or goes (#445, docs/engine/world-streaming.md): the target is at most 0.5 ms.</summary>
[MemoryDiagnoser]
public class StreamingBenchmarks : IDisposable
{
    private const int CellEntities = 10_000;

    private readonly World _world = new();
    private readonly Entity[] _entities = new Entity[CellEntities];
    private List<Prefab> _slices = [];

    [GlobalSetup]
    public void Setup()
    {
        using var world = new World();
        var mesh = ResourceHandle.Of<Mesh>(new BoxMesh());
        for (var i = 0; i < CellEntities; i++)
            world.Spawn(new LocalTransform(new Vector3(i % 100, 0f, i / 100f)), new MeshInstance(mesh));
        _slices = StreamedCell.Slice(Prefab.Capture(world));
    }

    /// <summary>The 1,024 entities that come in a frame of <see cref="WorldStreaming.EntitiesPerFrame"/> 1,000, and the same number gone again.</summary>
    [Benchmark]
    public void AFramesPartComesAndGoes()
    {
        var count = 0;
        for (var i = 0; i < 4; i++)
        {
            var slice = _slices[i];
            _world.Spawn(slice, _entities.AsSpan(count, slice.Count));
            count += slice.Count;
        }

        _world.Hierarchy.Despawn(_entities.AsSpan(0, count));
    }

    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }
}
