using System.Runtime.ExceptionServices;
using System.Text;

namespace MainframeEngine.Ecs;

/// <summary>
/// The systems of a <see cref="World"/> and the order they run in (docs/engine/ecs.md#schedules). Each
/// <see cref="Schedule"/> is planned once: its systems are sorted, then packed into batches so that no system shares a
/// batch with one it conflicts with (one writes a component or resource the other reads or writes) or must run after.
/// A batch runs its systems together on the job workers, each system split by chunk; then the batch's commands are
/// applied. The plan depends only on the systems' names and access, never on timing, so a run gives the same world on
/// any number of workers.
/// </summary>
public sealed class Schedules
{
    private readonly World _world;
    private readonly JobScheduler? _jobs;
    private readonly Stage[] _stages;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private JobHandle[] _handles = new JobHandle[16];

    /// <summary>Schedules for <paramref name="world"/>, on the engine's shared job workers.</summary>
    public Schedules(World world)
        : this(world, null)
    {
    }

    internal Schedules(World world, JobScheduler? jobs)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        _jobs = jobs;
        _stages = new Stage[Enum.GetValues<Schedule>().Length];
        for (var i = 0; i < _stages.Length; i++)
            _stages[i] = new Stage();
    }

    /// <summary>The world the systems run on.</summary>
    public World World => _world;

    /// <summary>Adds a system to its schedule. Its name must be new; the schedule is planned again at its next run.</summary>
    public void Add(EcsSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (system.Owner is not null)
            throw new InvalidOperationException($"System {system.Name} is already in a Schedules.");
        if (!_names.Add(system.Name))
            throw new InvalidOperationException($"A system named {system.Name} was already added.");

        system.Owner = this;
        system.DescribeAccess();
        system.Marker = new ProfilerMarker(system.Name);
        system.Job = new SystemJob(system);
        if (system.Access.UsesCommands)
            system.Buffer = _world.CreateCommands();
        if (system.Access.HasQuery)
            system.Query = BuildQuery(system.Access);

        var stage = _stages[(int)system.Schedule];
        stage.Systems.Add(system);
        stage.Batches = null;
    }

    /// <summary>Systems in <paramref name="schedule"/>.</summary>
    public int Count(Schedule schedule) => _stages[(int)schedule].Systems.Count;

    /// <summary>
    /// Runs every system of <paramref name="schedule"/>, batch by batch. After each batch the change tick advances and
    /// the batch's commands are applied, in system order. A system's exception is rethrown once its batch has stopped.
    /// </summary>
    public void Run(Schedule schedule)
    {
        var stage = _stages[(int)schedule];
        var batches = stage.Batches ??= Plan(stage.Systems);
        foreach (var batch in batches)
            RunBatch(batch);
    }

    /// <summary>
    /// The plan of <paramref name="schedule"/> as text, one line per batch: which systems run together and in what
    /// order. For logs, tests and agents.
    /// </summary>
    public string Describe(Schedule schedule)
    {
        var stage = _stages[(int)schedule];
        var batches = stage.Batches ??= Plan(stage.Systems);
        var text = new StringBuilder();
        for (var i = 0; i < batches.Length; i++)
        {
            text.Append(i).Append(": ");
            for (var s = 0; s < batches[i].Length; s++)
                text.Append(s == 0 ? "" : ", ").Append(batches[i][s].Name);
            text.Append('\n');
        }

        return text.ToString();
    }

    private Query BuildQuery(SystemAccess access)
    {
        var builder = _world.QueryBuilder();
        foreach (var id in access.Reads)
            builder.With(id);
        foreach (var id in access.Writes)
            builder.With(id);
        foreach (var id in access.With)
            builder.With(id);
        foreach (var id in access.Without)
            builder.Without(id);
        return builder.Build();
    }

    private void RunBatch(EcsSystem[] batch)
    {
        var jobs = _jobs ?? Jobs.Shared;
        if (_handles.Length < batch.Length)
            _handles = new JobHandle[batch.Length];

        var tick = _world.ChangeTick;
        Exception? failure = null;
        _world.BeginIteration();
        try
        {
            var scheduled = 0;
            foreach (var system in batch)
            {
                system.BindTo(_world);
                Gather(system);
                var jobChunks = system.Access.Sequential || system.Query is null ? Math.Min(system.ChunkCount, 1) : system.ChunkCount;
                _handles[scheduled++] = jobChunks == 0 ? default : jobs.Schedule(jobChunks, system.Job!, default, system.Marker);
            }

            // Every job must have stopped before rows may move again, also when one throws.
            for (var i = 0; i < scheduled; i++)
            {
                try
                {
                    _handles[i].Complete();
                }
                catch (Exception exception)
                {
                    failure ??= exception;
                }

                _handles[i] = default;
            }
        }
        finally
        {
            _world.EndIteration();
        }

        if (failure is not null)
        {
            foreach (var system in batch)
                system.Buffer?.Clear();
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        // Commands are stamped with a later tick than the batch, so the batch's own systems see them next time.
        foreach (var system in batch)
            system.LastRun = tick;
        _world.AdvanceChangeTick();
        foreach (var system in batch)
        {
            system.Buffer?.Apply();
        }

        _world.AdvanceChangeTick();
    }

    /// <summary>Lists the chunks the system will visit: its query's, or one placeholder when it has no query.</summary>
    private static void Gather(EcsSystem system)
    {
        system.ChunkCount = 0;
        if (system.Query is null)
        {
            system.Chunks[0] = default;
            system.ChunkCount = 1;
            return;
        }

        foreach (var chunk in system.Query)
        {
            if (system.ChunkCount == system.Chunks.Length)
                Array.Resize(ref system.Chunks, system.Chunks.Length * 2);
            system.Chunks[system.ChunkCount++] = chunk;
        }
    }

    /// <summary>
    /// Orders the systems (by name, then by their After and Before) and packs them into batches: a system goes in the
    /// first batch after every earlier system it conflicts with or must follow.
    /// </summary>
    private static EcsSystem[][] Plan(List<EcsSystem> systems)
    {
        var count = systems.Count;
        var sorted = systems.OrderBy(static s => s.Name, StringComparer.Ordinal).ToArray();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
            index[sorted[i].Name] = i;

        // mustFollow[b] holds the systems b runs after.
        var mustFollow = new List<int>[count];
        for (var i = 0; i < count; i++)
            mustFollow[i] = [];
        for (var i = 0; i < count; i++)
        {
            foreach (var name in sorted[i].Access.After)
                mustFollow[i].Add(Find(index, sorted[i], name, "after"));
            foreach (var name in sorted[i].Access.Before)
                mustFollow[Find(index, sorted[i], name, "before")].Add(i);
        }

        // Topological order, the smallest name first among the systems that are ready.
        var order = new List<int>(count);
        var placed = new bool[count];
        while (order.Count < count)
        {
            var next = -1;
            for (var i = 0; i < count && next < 0; i++)
            {
                if (!placed[i] && mustFollow[i].TrueForAll(p => placed[p]))
                    next = i;
            }

            if (next < 0)
            {
                var stuck = Enumerable.Range(0, count).Where(i => !placed[i]).Select(i => sorted[i].Name);
                throw new InvalidOperationException($"These systems order each other in a circle with After and Before: {string.Join(", ", stuck)}.");
            }

            placed[next] = true;
            order.Add(next);
        }

        var level = new int[count];
        var levels = 0;
        for (var o = 0; o < count; o++)
        {
            var current = order[o];
            for (var e = 0; e < o; e++)
            {
                var earlier = order[e];
                if (mustFollow[current].Contains(earlier) || sorted[current].Access.ConflictsWith(sorted[earlier].Access))
                    level[current] = Math.Max(level[current], level[earlier] + 1);
            }

            levels = Math.Max(levels, level[current] + 1);
        }

        var batches = new EcsSystem[levels][];
        for (var l = 0; l < levels; l++)
            batches[l] = order.Where(i => level[i] == l).Select(i => sorted[i]).ToArray();
        return batches;
    }

    private static int Find(Dictionary<string, int> index, EcsSystem system, string other, string relation)
    {
        if (index.TryGetValue(other, out var found))
            return found;
        throw new InvalidOperationException(
            $"System {system.Name} runs {relation} {other}, which is not in the {system.Schedule} schedule. Add it, or order against a system of the same schedule.");
    }

    private sealed class Stage
    {
        public readonly List<EcsSystem> Systems = [];
        public EcsSystem[][]? Batches;
    }

    /// <summary>A system as a job: one job chunk per ECS chunk, or all of them in order for a sequential system.</summary>
    private sealed class SystemJob(EcsSystem system) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            if (system.Access.Sequential)
            {
                for (var i = 0; i < system.ChunkCount; i++)
                    system.ExecuteChunk(system.Chunks[i]);
            }
            else
            {
                system.ExecuteChunk(system.Chunks[chunk]);
            }
        }
    }
}
