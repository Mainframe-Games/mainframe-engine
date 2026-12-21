using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Motion matching's search (G1g.4b, docs/animation/animation.md#motion-matching-search-g1g4b): one brute-force search
/// (<see cref="MotionDatabase.Search"/>) of a database of 10 k, 100 k and 500 k frames (about 3, 28 and 139 minutes at
/// 60 Hz), its features drifting smoothly (seeded) like recorded motion's; the query is a frame's features with noise, so early-out
/// works as it would mid-walk; the search starts from the cost of carrying on (the next frame), as playback's does. The budget is 0.1 ms at 100 k frames.
/// </summary>
[MemoryDiagnoser]
public class MotionMatchingBenchmarks
{
    private MotionDatabase _small = null!;
    private MotionDatabase _medium = null!;
    private MotionDatabase _large = null!;
    private readonly float[] _query = new float[MotionFeatures.Count];
    private float _carryOn;

    [GlobalSetup]
    public void Setup()
    {
        _small = Database(10_000);
        _medium = Database(100_000);
        _large = Database(500_000);
        var random = new Random(11);
        var frame = _medium.FeaturesOf(42_000);
        for (var i = 0; i < _query.Length; i++)
            _query[i] = frame[i] + (float)(random.NextDouble() - 0.5) * 0.2f;
        // As playback searches: anything must beat carrying on with the frame playing (the next one).
        _carryOn = MotionSearch.Cost(_medium.FeaturesOf(42_001), _query);
    }

    [Benchmark]
    public int Search10k() => _small.Search(_query, out _, maxCost: _carryOn);

    [Benchmark]
    public int Search100k() => _medium.Search(_query, out _, maxCost: _carryOn);

    [Benchmark]
    public int Search500k() => _large.Search(_query, out _, maxCost: _carryOn);

    // Like recorded motion: each feature drifts smoothly (two sines a dimension, new ones every 2 s "clip"), plus noise.
    private static MotionDatabase Database(int frames)
    {
        var random = new Random(7);
        var features = new float[frames * MotionFeatures.Count];
        var frequency = new float[MotionFeatures.Count * 2];
        var phase = new float[MotionFeatures.Count * 2];
        for (var f = 0; f < frames; f++)
        {
            if (f % 120 == 0)
                for (var i = 0; i < frequency.Length; i++)
                {
                    frequency[i] = 0.02f + (float)random.NextDouble() * 0.15f;
                    phase[i] = (float)(random.NextDouble() * Math.PI * 2);
                }

            for (var i = 0; i < MotionFeatures.Count; i++)
                features[f * MotionFeatures.Count + i] = MathF.Sin(f * frequency[i * 2] + phase[i * 2]) + 0.5f * MathF.Sin(f * frequency[i * 2 + 1] + phase[i * 2 + 1]) +
                                                         (float)(random.NextDouble() - 0.5) * 0.05f;
        }

        var database = new MotionDatabase();
        database.SetData(60f, [new MotionClip("random", "random", 0, frames, false)], new float[frames * MotionDatabase.PoseStride], features,
            new byte[frames], new float[MotionFeatures.Count], Enumerable.Repeat(1f, MotionFeatures.Count).ToArray(), MotionFeatureWeights.Default);
        return database;
    }
}
