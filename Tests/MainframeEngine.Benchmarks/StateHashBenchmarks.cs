using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The hash of a world that a recording writes each tick (docs/input/input-replay.md#state-hashes): 100,000 entities with a place, a velocity
/// and a component with a gap in it. All of it, what moved (places only) and nothing changed. 0 B.
/// </summary>
[MemoryDiagnoser]
public class StateHashBenchmarks : IDisposable
{
    private struct Gapped
    {
        public bool Flag;
        public int Number;
    }

    private World _world = null!;
    private StateHash _hash = null!;
    private Query _places = null!;

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        for (var i = 0; i < 100_000; i++)
            _world.Spawn(LocalTransform.Identity, GlobalTransform.Identity, new BenchVelocity { Value = new Vector3(i) }, new Gapped { Flag = i % 2 == 0, Number = i });
        _places = _world.Query<LocalTransform>();
        _hash = new StateHash(_world);
        _hash.Compute();
    }

    [Benchmark]
    public ulong Whole100k() => new StateHash(_world).Compute();

    [Benchmark]
    public ulong Moved100k()
    {
        foreach (var chunk in _places)
            chunk.Column<LocalTransform>()[0].Translation.X++; // marks the column
        return _hash.Compute();
    }

    [Benchmark]
    public ulong Unchanged100k() => _hash.Compute();

    [GlobalCleanup]
    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }
}
