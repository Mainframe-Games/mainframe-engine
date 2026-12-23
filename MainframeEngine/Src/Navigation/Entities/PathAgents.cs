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
    private readonly Stack<int> _free = new();
    private Slot[] _slots = new Slot[16];
    private int _slotCount = 1; // slot 0 is none
    private uint _step;
    private Query? _query;
    private World? _world;

    private struct Slot
    {
        public TPath? Path;
        public Entity Owner;
        public uint Seen; // the last step that met the owner
    }

    /// <summary>The limits an agent follows its path by.</summary>
    protected readonly record struct Limits(float PathDistance, float TargetDistance, float MaxDistance, float RepathDistance);

    /// <summary>The workers (tests set their own); null for the shared ones.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>Paths that agents have now, for tests.</summary>
    internal int PathsInUse => _slotCount - 1 - _free.Count;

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

    protected abstract int CountOf(TPath path);

    protected abstract Vector3 PointOf(TPath path, int index);

    /// <summary>The path of an agent; null when it has none.</summary>
    public TPath? PathOf(ref TAgent agent)
    {
        var slot = ProgressOf(ref agent).Slot;
        return slot > 0 && slot < _slotCount && ProgressOf(ref agent).HasPath && _slots[slot].Owner != Entity.Null ? _slots[slot].Path : null;
    }

    /// <summary>All paths are for another map: every agent starts over.</summary>
    protected void Reset()
    {
        _free.Clear();
        for (var i = _slotCount - 1; i > 0; i--)
        {
            _slots[i].Owner = Entity.Null;
            _free.Push(i);
        }
    }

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

        _step++;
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

        TakeBackPaths();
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
            StepAgent(ref agent, view, i, IsActive(agent) ? _slots[ProgressOf(ref agent).Slot].Path : null, thread);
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
            if (progress.Slot <= 0 || progress.Slot >= _slotCount || _slots[progress.Slot].Owner != entities[i])
            {
                progress = default;
                if (!_free.TryPop(out progress.Slot))
                {
                    progress.Slot = _slotCount++;
                    if (progress.Slot == _slots.Length)
                        Array.Resize(ref _slots, _slots.Length * 2);
                }

                ref var slot = ref _slots[progress.Slot];
                slot.Path ??= NewPath();
                slot.Owner = entities[i];
            }

            _slots[progress.Slot].Seen = _step;
            if (!progress.HasPath || progress.Goal != TargetOf(agents[i]) || progress.Iteration != MapIteration && !progress.Done)
                due++;
        }

        return due;
    }

    private void TakeBackPaths()
    {
        for (var i = 1; i < _slotCount; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Owner == Entity.Null || slot.Seen == _step)
                continue;
            slot.Owner = Entity.Null;
            _free.Push(i);
        }
    }

    /// <summary>The rules of <see cref="NavigationAgent2D"/>. Returns the point to move towards.</summary>
    protected Vector3 Follow<TSearch>(ref PathProgress progress, in Limits limits, Vector3 origin, Vector3 target, TPath path, TSearch search, ref PathAgentState state)
        where TSearch : struct, ISearch
    {
        var find = !progress.HasPath || progress.Iteration != MapIteration && !progress.Done;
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
