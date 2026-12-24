using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// <see cref="NearbyEntities"/> with 100,000 entities on a square kilometre (issue #446): building the grid, on all workers, and 1,000 questions on one
/// thread for what is within 8 m (20 entities) and for the nearest 8 within 20 m. The targets on the M5 are 0.5 ms for the first and 0.2 ms for the second. 0 B.
/// </summary>
[MemoryDiagnoser]
public class NearbyBenchmarks : IDisposable
{
    private const int Entities = 100_000;
    private readonly Vector3[] _places = new Vector3[1_000];
    private readonly NearbyEntities _nearby = new();
    private World _world = null!;

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        var random = new Random(1);
        for (var i = 0; i < Entities; i++)
            _world.Spawn(new LocalTransform(Place(random)), new Findable());
        foreach (ref var place in _places.AsSpan())
            place = Place(random);
        _nearby.Rebuild(_world);
    }

    [Benchmark]
    public void Rebuild100k() => _nearby.Rebuild(_world);

    [Benchmark]
    public int FindInRadius1000Times()
    {
        var found = 0;
        foreach (var place in _places)
        {
            foreach (var hit in _nearby.FindInRadius(place, 8f))
                found += hit.Entity.Index & 1;
        }

        return found;
    }

    [Benchmark]
    public int FindNearest1000Times()
    {
        Span<NearbyEntity> nearest = stackalloc NearbyEntity[8];
        var found = 0;
        foreach (var place in _places)
            found += _nearby.FindNearest(place, 20f, nearest);
        return found;
    }

    private static Vector3 Place(Random random) => new(random.NextSingle() * 1_000f, random.NextSingle() * 2f, random.NextSingle() * 1_000f);

    public void Dispose()
    {
        _world?.Dispose();
        GC.SuppressFinalize(this);
    }
}
