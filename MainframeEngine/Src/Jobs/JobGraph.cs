namespace MainframeEngine;

/// <summary>
/// A fixed set of jobs and what each waits for, built once and scheduled every frame (an ECS schedule's systems). The
/// chunk counts may change between runs, the edges may not. <see cref="Run"/> takes the scheduler's lock once for the
/// whole graph and allocates nothing.
/// </summary>
internal sealed class JobGraph
{
    private readonly Node[] _nodes;
    private readonly JobHandle[] _handles;

    /// <param name="nodes">The jobs; each may only wait for nodes before it.</param>
    public JobGraph(Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        for (var i = 0; i < nodes.Length; i++)
        {
            foreach (var after in nodes[i].After)
            {
                if (after < 0 || after >= i)
                    throw new ArgumentException($"Node {i} waits for node {after}; a node can only wait for nodes before it.", nameof(nodes));
            }
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            nodes[i].IsLast = true;
            foreach (var after in nodes[i].After)
                nodes[after].IsLast = false;
        }

        _nodes = nodes;
        _handles = new JobHandle[nodes.Length];
    }

    public int Count => _nodes.Length;

    /// <summary>Sets how many chunks node <paramref name="node"/> runs next time; 0 skips its job but keeps its order.</summary>
    public void SetChunks(int node, int chunks) => _nodes[node].Chunks = chunks;

    /// <summary>
    /// Runs the graph on <paramref name="jobs"/> and waits for all of it; the calling thread helps. When a job failed,
    /// the jobs behind it did not run, every other one has finished, and the first failure in node order is returned.
    /// </summary>
    public Exception? Run(JobScheduler jobs)
    {
        var all = jobs.ScheduleGraph(_nodes, _handles, default, JobLane.Frame);
        try
        {
            all.Complete();
            return null;
        }
        catch (Exception)
        {
            // A failed job keeps its slot until its handle is completed.
            Exception? first = null;
            foreach (var handle in _handles)
            {
                try
                {
                    handle.Complete();
                }
                catch (Exception exception)
                {
                    first ??= exception;
                }
            }

            return first;
        }
        finally
        {
            Array.Clear(_handles);
        }
    }

    /// <summary>One job of a graph.</summary>
    internal struct Node(IJobChunk job, int[] after, ProfilerMarker marker)
    {
        public readonly IJobChunk Job = job;

        /// <summary>The nodes this one waits for, by index.</summary>
        public readonly int[] After = after;

        public readonly ProfilerMarker Marker = marker;

        public int Chunks;

        /// <summary>No node waits for this one (set by the graph).</summary>
        public bool IsLast;
    }
}
