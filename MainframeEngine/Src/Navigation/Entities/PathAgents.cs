using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Moves every path agent of a world on along its path after the map's sync, and finds the paths that are due, on the job workers
/// (#369). The paths are kept here, one per agent, and go back to a pool when the agent's entity is gone. An agent's step reads the map, which
/// does not change until the next sync, and writes only itself and its path, so the result is the same on any number of workers.
/// </summary>
/// <typeparam name="TAgent">The component.</typeparam>
/// <typeparam name="TPath">The kind of path.</typeparam>
internal abstract class PathAgents<TAgent, TPath> : IJobChunk
    where TAgent : unmanaged
    where TPath : class
{
    private const int RowsPerSlice = 64;
    private const int RowsPerSliceOfPaths = 4; // while many paths are due: one costs as much as following hundreds
    private const int AgentsForJobs = 1024;    // fewer are done before a sleeping worker would have started
    private const int PathsForJobs = 4;

    private readonly List<ChunkView> _slices = [];
    private readonly EntitySlots<TPath> _paths = new();
    private readonly Func<TPath> _newPath;
    private Query? _query;
    private World? _world;

    protected PathAgents() => _newPath = NewPath;

    /// <summary>The limits an agent follows its path by.</summary>
    protected readonly record struct Limits(float PathDistance, float TargetDistance, float MaxDistance, float RepathDistance);

    /// <summary>The workers (tests set their own); null for the shared ones.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>Paths that agents have now, for tests.</summary>
    internal int PathsInUse => _paths.InUse;

    protected abstract TPath NewPath();

    protected abstract Query QueryOf(World world);

    protected abstract ref PathProgress ProgressOf(ref TAgent agent);

    protected abstract bool IsActive(in TAgent agent);

    protected abstract Vector3 TargetOf(in TAgent agent);

    /// <summary>Before the agents step, on the main thread: what each thread needs to search the map.</summary>
    protected abstract void Prepare(int threads);

    /// <summary>One agent; <paramref name="path"/> is null for one that is not active.</summary>
    protected abstract void StepAgent(ref TAgent agent, in ChunkView view, int row, TPath? path, int thread);

    /// <summary>The map's iteration.</summary>
    protected abstract uint MapIteration { get; }

    protected abstract PathAgentState StateOf(in TAgent agent);

    /// <summary>Whether the map's last changes ask for a new path. Every agent asks once per iteration.</summary>
    protected virtual bool IsOutdated(TPath path, in PathProgress progress, PathAgentState state) => !progress.Done;

    protected abstract int CountOf(TPath path);

    protected abstract Vector3 PointOf(TPath path, int index);

    /// <summary>The path of an agent; null when it has none.</summary>
    public TPath? PathOf(ref TAgent agent)
    {
        ref var progress = ref ProgressOf(ref agent);
        return progress.HasPath ? _paths.Find(progress.Slot) : null;
    }

    /// <summary>All paths are for another map: every agent starts over.</summary>
    protected void Reset() => _paths.Clear();

    /// <summary>Whether there is something to do: agents, or paths to take back from the last ones.</summary>
    public bool HasAgents(World world)
    {
        if (PathsInUse > 0)
            return true;
        foreach (var chunk in QueryOf(world))
            return chunk.Count > 0;
        return false;
    }

    protected void Step(World world)
    {
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            _query = QueryOf(world);
            Reset();
        }

        _paths.Begin();
        _slices.Clear();
        var agents = 0;
        var due = 0;
        foreach (var chunk in _query!)
        {
            agents += chunk.Count;
            due += GivePaths(chunk);
        }

        var rows = due * 16 >= agents ? RowsPerSliceOfPaths : RowsPerSlice;
        foreach (var chunk in _query)
            for (var start = 0; start < chunk.Count; start += rows)
                _slices.Add(chunk.Slice(start, Math.Min(rows, chunk.Count - start)));

        _paths.TakeBack();
        if (agents == 0)
            return;
        var scheduler = Scheduler ?? Jobs.Shared;
        Prepare(scheduler.ThreadSlots);
        if (agents >= AgentsForJobs || due >= PathsForJobs)
        {
            scheduler.Schedule(_slices.Count, this, default, NavigationMarkers.PathAgentsJob).Complete();
        }
        else
        {
            for (var i = 0; i < _slices.Count; i++)
                StepSlice(i, 0);
        }

        _slices.Clear();
    }

    void IJobChunk.Execute(int chunk, int thread) => StepSlice(chunk, thread);

    private void StepSlice(int slice, int thread)
    {
        var view = _slices[slice];
        var agents = view.Column<TAgent>();
        for (var i = 0; i < agents.Length; i++)
        {
            ref var agent = ref agents[i];
            StepAgent(ref agent, view, i, IsActive(agent) ? _paths[ProgressOf(ref agent).Slot] : null, thread);
        }
    }

    // Returns how many paths are due, but for the agents that were pushed off theirs. A copy of an entity comes with the original's slot, which is
    // not its own.
    private int GivePaths(in ChunkView chunk)
    {
        var due = 0;
        var entities = chunk.Entities;
        var agents = chunk.Column<TAgent>();
        for (var i = 0; i < agents.Length; i++)
        {
            if (!IsActive(agents[i]))
                continue;
            ref var progress = ref ProgressOf(ref agents[i]);
            if (!_paths.Meet(progress.Slot, entities[i]))
                progress = new PathProgress { Slot = _paths.Give(entities[i], _newPath) };
            if (!progress.HasPath || progress.Goal != TargetOf(agents[i]) || progress.Iteration != MapIteration && IsOutdated(_paths[progress.Slot], progress, StateOf(agents[i])))
                due++;
        }

        return due;
    }

    /// <summary>Goes on along the path. Returns the point to move towards.</summary>
    protected Vector3 Follow<TSearch>(ref PathProgress progress, in Limits limits, Vector3 origin, Vector3 target, TPath path, TSearch search, ref PathAgentState state)
        where TSearch : struct, ISearch
    {
        var find = !progress.HasPath;
        if (!find && progress.Iteration != MapIteration)
        {
            find = IsOutdated(path, progress, state);
            progress.Iteration = MapIteration;
        }

        if (target != progress.Goal)
        {
            progress.Goal = target;
            find |= !(limits.RepathDistance > 0f && progress.HasPath && Vector3.Distance(target, progress.PathTarget) <= limits.RepathDistance);
        }

        if (!find && progress.Done)
            return origin; // the state stays what it became

        var count = CountOf(path);
        if (!find && progress.Index > 0 && progress.Index < count)
        {
            var on = ClosestOnSegment(origin, PointOf(path, progress.Index - 1), PointOf(path, progress.Index));
            find = Vector3.Distance(origin, on) >= limits.MaxDistance;
        }

        if (find)
        {
            search.Find(path);
            count = CountOf(path);
            progress = progress with { PathTarget = target, Iteration = MapIteration, Index = 0, HasPath = true, Done = false, LastPointReached = false };
        }

        if (count == 0)
        {
            state = PathAgentState.NoPath;
            return origin;
        }

        while (!progress.LastPointReached && Vector3.Distance(origin, PointOf(path, progress.Index)) < limits.PathDistance)
        {
            if (progress.Index == count - 1)
                progress.LastPointReached = true;
            else
                progress.Index++;
        }

        if (Vector3.Distance(origin, target) < limits.TargetDistance)
            state = PathAgentState.Arrived;
        else if (progress.LastPointReached && Vector3.Distance(PointOf(path, count - 1), target) > limits.TargetDistance)
            state = PathAgentState.Ended;
        else
            state = PathAgentState.Following;
        progress.Done = state != PathAgentState.Following;
        return progress.Done ? origin : PointOf(path, progress.Index);
    }

    /// <summary>Finds a path when one is due.</summary>
    protected interface ISearch
    {
        void Find(TPath path);
    }

    private static Vector3 ClosestOnSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var length = Vector3.Dot(ab, ab);
        return length <= 0f ? a : a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / length, 0f, 1f);
    }
}
