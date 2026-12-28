using System.Runtime.ExceptionServices;
using System.Text;

namespace MainframeEngine.Ecs;

/// <summary>
/// The systems of a <see cref="World"/> and the order they run in (docs/engine/ecs.md#schedules). Each
/// <see cref="Schedule"/> is planned once into a fixed job graph: a system waits for the earlier systems it conflicts
/// with (one writes a component or resource the other reads or writes) or must run after, and starts as soon as they
/// have finished; the rest run side by side on the job workers, each split by chunk. Commands are applied at sync
/// points on the calling thread. The plan depends only on the systems' names and access, never on timing, so a run
/// gives the same world on any number of workers.
/// </summary>
public sealed class Schedules
{
    /// <summary>Runs of chunk slices a system is split into, per thread.</summary>
    private const int RunsPerThread = 4;

    private readonly World _world;
    private readonly JobScheduler? _jobs;
    private readonly Stage[] _stages;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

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
        Prepare(system);
        if (system.Access.UsesCommands)
            system.Buffer = _world.CreateCommands();
        if (system.Access.HasQuery)
            system.Query = BuildQuery(system.Access);
        system.AttachTo(_world);

        var stage = _stages[(int)system.Schedule];
        stage.Systems.Add(system);
        stage.Plan = null;
    }

    /// <summary>Every system, for code reload.</summary>
    internal IEnumerable<EcsSystem> Systems => _stages.SelectMany(static stage => stage.Systems);

    /// <summary>Throws what the first run of these systems together would throw: names used twice, and an After or Before that cannot be.</summary>
    internal static void Check(IReadOnlyCollection<EcsSystem> systems)
    {
        if (systems.GroupBy(static system => system.Name).FirstOrDefault(static group => group.Count() > 1) is { } twice)
            throw new InvalidOperationException($"There are two systems named {twice.Key}.");
        foreach (var system in systems)
            Prepare(system);
        foreach (var schedule in systems.GroupBy(static system => system.Schedule))
            _ = MakePlan([.. schedule]);
    }

    /// <summary>
    /// Takes a system out, for its next version. The events that it has not seen are kept for <see cref="Put"/>, so nothing may run in between. Of several, the last taken is the
    /// first to put back, for all to end up in the order that they were added in.
    /// </summary>
    internal TakenSystem Take(EcsSystem system)
    {
        var stage = _stages[(int)system.Schedule];
        var index = stage.Systems.IndexOf(system);
        stage.Systems.RemoveAt(index);
        stage.Plan = null;
        _names.Remove(system.Name);
        system.Owner = null;
        return new TakenSystem(system.Schedule, index, system.LastRun, system.Cursors.ConvertAll(static cursor => cursor.Detach()));
    }

    /// <summary>Adds the next version of a system: it goes on where the old one was.</summary>
    /// <param name="system">The system.</param>
    /// <param name="before">What <see cref="Take"/> gave for the old version.</param>
    /// <param name="successor">What has taken the place of the events that the old one read; the same object when nothing has.</param>
    internal void Put(EcsSystem system, TakenSystem before, Func<object, object?> successor)
    {
        Add(system);
        if (system.Schedule == before.Schedule)
        {
            var systems = _stages[(int)system.Schedule].Systems;
            systems.RemoveAt(systems.Count - 1);
            systems.Insert(before.Index, system);
        }

        system.LastRun = before.LastRun;
        foreach (var (events, position) in before.Cursors)
        {
            var next = successor(events);
            system.Cursors.Find(cursor => ReferenceEquals(cursor.Source, next))?.MoveTo(position);
        }
    }

    private static void Prepare(EcsSystem system)
    {
        if (system.Job is not null)
            return;
        system.DescribeAccess();
        system.Marker = new ProfilerMarker(system.Name);
        system.Job = new SystemJob(system);
        if (system.Access is { TakesWorld: true } and ({ HasQuery: true } or { LookupReads.Count: > 0 } or { LookupWrites.Count: > 0 }))
            throw new InvalidOperationException($"System {system.Name} declared access.WholeWorld() and components: it runs once, and looks for entities in the world itself.");
    }

    /// <summary>Systems in <paramref name="schedule"/>.</summary>
    public int Count(Schedule schedule) => _stages[(int)schedule].Systems.Count;

    /// <summary>
    /// Runs every system of <paramref name="schedule"/> and returns when all have finished and their commands are
    /// applied. When a system throws, the systems waiting for it do not run, the commands recorded since the last sync
    /// point are dropped, and the exception is rethrown once every system has stopped.
    /// </summary>
    public void Run(Schedule schedule)
    {
        var stage = _stages[(int)schedule];
        foreach (var segment in stage.Plan ??= MakePlan(stage.Systems))
            RunSegment(segment);

        // The last thing in the schedule, so that Extract and the renderer see where everything ended up.
        if (schedule == Schedule.PostUpdate)
            _world.PropagateTransforms(_jobs);
    }

    /// <summary>
    /// The plan of <paramref name="schedule"/> as text, for logs, tests and agents: one line per system in order, with
    /// the systems it waits for after <c>&lt;-</c>, and a <c>-- sync</c> line where commands are applied in between.
    /// </summary>
    public string Describe(Schedule schedule)
    {
        var stage = _stages[(int)schedule];
        var text = new StringBuilder();
        foreach (var segment in stage.Plan ??= MakePlan(stage.Systems))
        {
            if (text.Length > 0)
                text.Append("-- sync\n");
            for (var i = 0; i < segment.Systems.Length; i++)
            {
                text.Append(segment.Systems[i].Name);
                var after = segment.After[i];
                for (var a = 0; a < after.Length; a++)
                    text.Append(a == 0 ? " <- " : ", ").Append(segment.Systems[after[a]].Name);
                text.Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>The plan of <paramref name="schedule"/>, in order: what <see cref="Describe"/> writes, for tools.</summary>
    internal IEnumerable<PlannedSystem> Plan(Schedule schedule)
    {
        var stage = _stages[(int)schedule];
        var segments = stage.Plan ??= MakePlan(stage.Systems);
        for (var s = 0; s < segments.Length; s++)
        {
            var segment = segments[s];
            for (var i = 0; i < segment.Systems.Length; i++)
                yield return new PlannedSystem(segment.Systems[i], Array.ConvertAll(segment.After[i], after => segment.Systems[after]), s);
        }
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

    private void RunSegment(Segment segment)
    {
        var systems = segment.Systems;
        foreach (var system in systems)
        {
            system.BindTo(_world);
            foreach (var cursor in system.Cursors)
                cursor.Begin();
        }

        if (systems[0].Access.TakesWorld) // alone in its segment
        {
            RunAlone(systems[0]);
            return;
        }

        var jobs = _jobs ?? Jobs.Shared;
        var runs = (jobs.WorkerCount + 1) * RunsPerThread;
        Exception? failure;
        _world.BeginIteration(); // rows stay where they are until every system has stopped
        try
        {
            for (var i = 0; i < systems.Length; i++)
            {
                // Each system writes at a tick of its own, in plan order: a system then sees, through HasChanged, what
                // ran after it last time and not what it wrote itself.
                var system = systems[i];
                system.RunTick = _world.AdvanceChangeTick();
                Gather(system);

                // A cheap system is done with 16 KB of rows in well under a microsecond, less than claiming one costs
                // when every thread does: hand out runs of slices, enough of them to even out slow cores.
                system.SlicesPerJob = system.Access.Sequential
                    ? Math.Max(system.SliceCount, 1)
                    : Math.Max((system.SliceCount + runs - 1) / runs, 1);
                segment.Graph.SetChunks(i, (system.SliceCount + system.SlicesPerJob - 1) / system.SlicesPerJob);
            }

            failure = segment.Graph.Run(jobs);
        }
        finally
        {
            _world.EndIteration();
        }

        _world.AdvanceChangeTick();
        if (failure is not null)
        {
            foreach (var system in systems)
                system.Buffer?.Clear();
            ExceptionDispatchInfo.Throw(failure);
        }

        foreach (var system in systems)
        {
            system.LastRun = system.RunTick;
            foreach (var cursor in system.Cursors)
                cursor.End();
            system.Buffer?.Apply();
        }

        _world.AdvanceChangeTick();
    }

    /// <summary>Runs a system that takes the world. Nothing is iterated meanwhile, so it may change what it likes.</summary>
    private void RunAlone(EcsSystem system)
    {
        system.RunTick = _world.AdvanceChangeTick();
        try
        {
            using (system.Marker.Auto())
                system.ExecuteChunk(default);
        }
        catch
        {
            system.Buffer?.Clear();
            throw;
        }

        system.LastRun = system.RunTick;
        foreach (var cursor in system.Cursors)
            cursor.End();
        system.Buffer?.Apply();
        _world.AdvanceChangeTick();
    }

    /// <summary>Lists the chunk slices the system will visit: its query's, or one placeholder when it has no query.</summary>
    private static void Gather(EcsSystem system)
    {
        system.SliceCount = 0;
        if (system.Query is null)
        {
            system.Slices[0] = default;
            system.SliceCount = 1;
            return;
        }

        foreach (var chunk in system.Query)
        {
            var view = chunk.At(system.RunTick);
            var rows = view.SliceRows;
            for (var start = 0; start < view.Count; start += rows)
            {
                if (system.SliceCount == system.Slices.Length)
                    Array.Resize(ref system.Slices, system.Slices.Length * 2);
                system.Slices[system.SliceCount++] = view.Slice(start, Math.Min(rows, view.Count - start));
            }
        }
    }

    /// <summary>
    /// Orders the systems (by name, then by their After and Before), splits them into segments with a sync point in
    /// between wherever a system must run after one that records commands, and gives each segment its job graph.
    /// </summary>
    private static Segment[] MakePlan(List<EcsSystem> systems)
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

        // waitsFor[c] holds every earlier system c conflicts with or must follow, in order.
        var waitsFor = new List<int>[count];
        var segmentOf = new int[count];
        var segments = 0;
        for (var o = 0; o < count; o++)
        {
            var current = order[o];
            waitsFor[current] = [];
            for (var e = 0; e < o; e++)
            {
                var earlier = order[e];
                var ordered = mustFollow[current].Contains(earlier);
                if (!ordered && !sorted[current].Access.ConflictsWith(sorted[earlier].Access))
                    continue;
                waitsFor[current].Add(earlier);
                var alone = sorted[current].Access.TakesWorld || sorted[earlier].Access.TakesWorld;
                var sync = alone || (ordered && sorted[earlier].Access.UsesCommands) ? 1 : 0;
                segmentOf[current] = Math.Max(segmentOf[current], segmentOf[earlier] + sync);
            }

            segments = Math.Max(segments, segmentOf[current] + 1);
        }

        var plan = new Segment[segments];
        for (var s = 0; s < segments; s++)
        {
            var members = order.Where(i => segmentOf[i] == s).ToList();
            var after = new int[members.Count][];
            var behind = new HashSet<int>[members.Count]; // everything a member waits for, directly or not
            for (var m = 0; m < members.Count; m++)
            {
                var direct = waitsFor[members[m]].Select(w => members.IndexOf(w)).Where(static w => w >= 0).ToList();
                behind[m] = [.. direct];
                foreach (var d in direct)
                    behind[m].UnionWith(behind[d]);

                // An edge another edge already implies only costs time.
                after[m] = direct.Where(d => !direct.Exists(other => behind[other].Contains(d))).ToArray();
            }

            plan[s] = new Segment(members.Select(i => sorted[i]).ToArray(), after);
        }

        return plan;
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
        public Segment[]? Plan;
    }

    /// <summary>Systems that run between two sync points, in plan order, and the graph that runs them.</summary>
    private sealed class Segment(EcsSystem[] systems, int[][] after)
    {
        public readonly EcsSystem[] Systems = systems;
        public readonly int[][] After = after;
        public readonly JobGraph Graph = new(systems.Select((system, i) => new JobGraph.Node(system.Job!, after[i], system.Marker)).ToArray());
    }

    /// <summary>A system as a job: each job chunk is a run of slices, all of them for a sequential system, joined where they adjoin.</summary>
    private sealed class SystemJob(EcsSystem system) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            var start = chunk * system.SlicesPerJob;
            var end = Math.Min(start + system.SlicesPerJob, system.SliceCount);
            var view = system.Slices[start];
            for (var i = start + 1; i < end; i++)
            {
                if (view.TryJoin(system.Slices[i], out var joined))
                {
                    view = joined;
                    continue;
                }

                system.ExecuteChunk(view);
                view = system.Slices[i];
            }

            system.ExecuteChunk(view);
        }
    }
}

/// <summary>A system in the plan of its schedule: those it waits for, and how many times commands were applied before it.</summary>
internal readonly record struct PlannedSystem(EcsSystem System, EcsSystem[] After, int Sync);

/// <summary>Where a system was when it was taken out of its schedule: its place, when it last ran, and up to which event it had read of each kind.</summary>
internal readonly record struct TakenSystem(Schedule Schedule, int Index, ulong LastRun, List<(object Events, long Position)> Cursors);
