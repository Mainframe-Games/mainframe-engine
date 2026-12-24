using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="PathAgent2D"/>s of a world on a <see cref="NavigationMap2D"/>.</summary>
internal sealed class PathAgents2D : PathAgents<PathAgent2D, NavigationPath2D>
{
    private NavigationQueryScratch[] _scratch = [];
    private NavigationMap2D? _map;
    private uint _preparedFor;

    public void Step(World world, NavigationMap2D map)
    {
        if (!ReferenceEquals(_map, map))
        {
            _map = map;
            _scratch = [];
            Reset();
        }

        using var scope = NavigationMarkers.PathAgents.Auto();
        Step(world);
    }

    protected override NavigationPath2D NewPath() => new(32);

    protected override Query QueryOf(World world) => world.Query<PathAgent2D, LocalTransform2D>();

    protected override ref PathProgress ProgressOf(ref PathAgent2D agent) => ref agent.Progress;

    protected override bool IsActive(in PathAgent2D agent) => agent.Active;

    protected override Vector3 TargetOf(in PathAgent2D agent) => new(agent.Target, 0f);

    protected override PathAgentState StateOf(in PathAgent2D agent) => agent.State;

    protected override uint MapIteration => _map!.IterationId;

    protected override int CountOf(NavigationPath2D path) => path.Count;

    protected override Vector3 PointOf(NavigationPath2D path, int index) => new(path.Points[index], 0f);

    protected override void Prepare(int threads)
    {
        if (_scratch.Length >= threads && _preparedFor == MapIteration)
            return;
        _preparedFor = MapIteration;
        if (_scratch.Length < threads)
            Array.Resize(ref _scratch, threads);
        for (var i = 0; i < _scratch.Length; i++)
            (_scratch[i] ??= new NavigationQueryScratch()).Prepare(_map!);
    }

    protected override void StepAgent(ref PathAgent2D agent, in ChunkView view, int row, NavigationPath2D? path, int thread)
    {
        var origin = EntityPlace.In2D(view, row);
        if (path is null)
        {
            agent.Progress = default;
            agent.Link = Entity.Null;
            (agent.State, agent.Next) = (PathAgentState.Idle, origin);
            return;
        }

        var limits = new Limits(agent.PathDesiredDistance, agent.TargetDesiredDistance, agent.PathMaxDistance, agent.TargetRepathDistance);
        var search = new Search(_map!, new NavigationPathQuery2D(origin, agent.Target, agent.Layers, agent.Postprocessing), _scratch[thread]);
        var state = agent.State;
        var next = Follow(ref agent.Progress, limits, new Vector3(origin, 0f), new Vector3(agent.Target, 0f), path, search, ref state);
        (agent.State, agent.Next) = (state, new Vector2(next.X, next.Y));
        agent.Link = state == PathAgentState.Following ? path.LinkTo(agent.Progress.Index) : Entity.Null;
    }

    private readonly struct Search(NavigationMap2D map, NavigationPathQuery2D query, NavigationQueryScratch scratch) : ISearch
    {
        public void Find(NavigationPath2D path) => map.Query(query, path, scratch);
    }
}
