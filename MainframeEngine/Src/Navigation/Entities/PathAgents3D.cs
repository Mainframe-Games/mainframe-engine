using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="PathAgent3D"/>s of a world on a <see cref="NavigationMap3D"/>.</summary>
internal sealed class PathAgents3D : PathAgents<PathAgent3D, NavigationPath3D>
{
    private NavigationQueryScratch[] _scratch = [];
    private NavigationMap3D? _map;
    private WorldCell _origin;

    public void Step(World world, NavigationMap3D map, WorldCell origin)
    {
        _origin = origin;
        if (!ReferenceEquals(_map, map))
        {
            _map = map;
            _scratch = [];
            Reset();
        }

        using var scope = NavigationMarkers.PathAgents.Auto();
        Step(world);
    }

    protected override NavigationPath3D NewPath() => new(32);

    protected override Query QueryOf(World world) => world.Query<PathAgent3D, LocalTransform>();

    protected override ref PathProgress ProgressOf(ref PathAgent3D agent) => ref agent.Progress;

    protected override bool IsActive(in PathAgent3D agent) => agent.Active;

    protected override Vector3 TargetOf(in PathAgent3D agent) => agent.Target;

    protected override PathAgentState StateOf(in PathAgent3D agent) => agent.State;

    // One that stood at the end of the loaded ground goes on when more comes.
    protected override bool IsOutdated(NavigationPath3D path, in PathProgress progress, PathAgentState state) =>
        (!progress.Done || state != PathAgentState.Arrived) && _map!.HasChangedFor(path, progress.Iteration);

    protected override uint MapIteration => _map!.IterationId;

    protected override int CountOf(NavigationPath3D path) => path.Count;

    protected override Vector3 PointOf(NavigationPath3D path, int index) => path.Points[index];

    protected override void Prepare(int threads)
    {
        var had = _scratch.Length;
        if (had < threads)
            Array.Resize(ref _scratch, threads);
        for (var i = had; i < _scratch.Length; i++)
            _scratch[i] = new NavigationQueryScratch();
        foreach (var region in _map!.Grids)
            foreach (var scratch in _scratch)
                scratch.GridFor(region.Grid);
        foreach (var surface in _map.Surfaces)
            surface.PrepareThreads(_scratch.Length);
    }

    protected override void StepAgent(ref PathAgent3D agent, in ChunkView view, int row, NavigationPath3D? path, int thread)
    {
        var cell = EntityPlace.CellOffset(view, row, _origin);
        var position = EntityPlace.In3D(view, row, _origin);
        if (path is null)
        {
            agent.Progress = default;
            (agent.State, agent.Next) = (PathAgentState.Idle, position - cell);
            return;
        }

        var up = new Vector3(0f, agent.HeightOffset, 0f);
        var origin = position - up;
        var limits = new Limits(agent.PathDesiredDistance, agent.TargetDesiredDistance, agent.PathMaxDistance, agent.TargetRepathDistance);
        var search = new Search(_map!, new NavigationPathQuery3D(origin, agent.Target, agent.Layers, agent.Postprocessing), _scratch[thread], thread);
        var state = agent.State;
        var next = Follow(ref agent.Progress, limits, origin, agent.Target, path, search, ref state);
        (agent.State, agent.Next) = (state, (state == PathAgentState.Following ? next + up : position) - cell);
    }

    private readonly struct Search(NavigationMap3D map, NavigationPathQuery3D query, NavigationQueryScratch scratch, int thread) : ISearch
    {
        public void Find(NavigationPath3D path) => map.Query(query, path, scratch, thread);
    }
}
