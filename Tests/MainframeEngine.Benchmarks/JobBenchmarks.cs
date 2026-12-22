using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The job system (#242, docs/engine/jobs.md): a parallel-for over 1M floats in 64 chunks at 0, 1 and the default worker
/// count, the cost of scheduling and completing a one-chunk empty job (the floor under any job), and of replaying a graph
/// of 40 empty nodes (the floor under an ECS schedule of 40 systems, #439). All 0 B.
/// </summary>
[MemoryDiagnoser]
public class JobBenchmarks : IDisposable
{
    private const int ChunkSize = 16 * 1024;
    private readonly float[] _values = new float[64 * ChunkSize];
    private JobScheduler _jobs = null!;
    private Action<int> _add = null!;
    private Action<int> _empty = null!;
    private JobGraph _graph = null!;

    [Params(0, 1, -1)] // -1: the default count
    public int Workers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _jobs = new JobScheduler(Workers < 0 ? JobScheduler.DefaultWorkerCount : Workers, "Benchmark job worker");
        _add = Add;
        _empty = static _ => { };
        _jobs.Schedule(4, _empty, default, default).Complete(); // the workers started

        // The shape of a schedule: ten chains side by side, each system waiting for the one before it.
        var nodes = new JobGraph.Node[40];
        for (var i = 0; i < nodes.Length; i++)
            nodes[i] = new JobGraph.Node(new EmptyNode(), i < 10 ? [] : [i - 10], default) { Chunks = 1 };
        _graph = new JobGraph(nodes);
    }

    [GlobalCleanup]
    public void Cleanup() => _jobs.Dispose();

    public void Dispose()
    {
        _jobs?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Description = "Parallel-for, 1M floats in 64 chunks")]
    public void ParallelFor() => _jobs.Schedule(_values.Length / ChunkSize, _add, default, default).Complete();

    [Benchmark(Description = "Schedule + complete, one empty chunk")]
    public void EmptyJob() => _jobs.Schedule(1, _empty, default, default).Complete();

    [Benchmark(Description = "Graph replay, 40 empty nodes")]
    public void GraphReplay() => _graph.Run(_jobs);

    private void Add(int chunk)
    {
        foreach (ref var value in _values.AsSpan(chunk * ChunkSize, ChunkSize))
            value = value * 0.5f + 1f;
    }

    private sealed class EmptyNode : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
        }
    }
}
