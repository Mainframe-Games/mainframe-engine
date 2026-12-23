using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// Works out every <see cref="GlobalTransform"/> from the <see cref="LocalTransform"/>s, and the 2D ones the same way (docs/engine/transforms.md#propagation):
/// first the entities without a parent, chunk by chunk, then the trees of the <see cref="Hierarchy"/>, each job a run of subtrees.
/// Skips chunks nobody wrote and everything below a transform that came out as it was.
/// </summary>
internal sealed unsafe class TransformPropagation
{
    /// <summary>Below this many entities, waking the workers costs more than they save.</summary>
    private const int JobsFrom = 2048;

    private readonly World _world;
    private readonly Hierarchy _hierarchy;
    private readonly Query _roots;
    private readonly Query _roots2D;
    private readonly Query _attached;
    private readonly Query _attached2D;
    private readonly Query _attachedCells;
    private readonly JobGraph _graph;

    private Chunk[] _rootChunks = new Chunk[16]; // those with something to do
    private int _rootChunkCount;
    private int _firstChunk2D; // the 3D ones come before
    private bool[] _changed = []; // by chunk id: local transforms of attached entities were written
    private bool[] _written = []; // by chunk id: a global transform came out different
    private bool[] _cellsWritten = []; // by chunk id: world cells changed, and with them the local transforms of roots
    private bool _childrenChanged;
    private uint _lastRun;

    public TransformPropagation(World world, Hierarchy hierarchy)
    {
        _world = world;
        _hierarchy = hierarchy;
        _roots = world.QueryBuilder().With<LocalTransform>().With<GlobalTransform>().Without<Parent>().Build();
        _roots2D = world.QueryBuilder().With<LocalTransform2D>().With<GlobalTransform2D>().Without<Parent>().Build();
        _attached = world.QueryBuilder().With<LocalTransform>().With<GlobalTransform>().With<Parent>().Build();
        _attached2D = world.QueryBuilder().With<LocalTransform2D>().With<GlobalTransform2D>().With<Parent>().Build();
        _attachedCells = world.Query<WorldCell, Parent>();
        _graph = new JobGraph(
        [
            new JobGraph.Node(new RootsJob(this), [], EngineMarkers.Transforms),
            new JobGraph.Node(new TopJob(this), [0], EngineMarkers.Transforms),
            new JobGraph.Node(new TreesJob(this), [1], EngineMarkers.Transforms),
        ]);
    }

    public void Run(JobScheduler? jobs)
    {
        using var scope = EngineMarkers.Transforms.Auto();
        _world.ThrowIfIterating();
        _hierarchy.Update();

        // No system runs now, so what is written from here on is newer than everything before.
        var tick = _world.AdvanceChangeTick();
        if (_written.Length < _world.ChunkIdCount)
        {
            _written = new bool[_world.ChunkIdCount];
            _changed = new bool[_world.ChunkIdCount];
            _cellsWritten = new bool[_world.ChunkIdCount];
        }

        _rootChunkCount = 0;
        var entities = GatherRoots<LocalTransform, GlobalTransform>(_roots);
        _firstChunk2D = _rootChunkCount;
        entities += GatherRoots<LocalTransform2D, GlobalTransform2D>(_roots2D);
        var attached = GatherAttached<LocalTransform>(_attached) + GatherAttached<LocalTransform2D>(_attached2D);
        _childrenChanged = attached > 0 || _hierarchy.AllDirty;
        entities += attached;
        if (entities > 0 || _hierarchy.AllDirty || _hierarchy.Dirty.Contains(true))
        {
            Propagate(entities, jobs ?? Jobs.Shared);
            Stamp<GlobalTransform>(_roots, tick);
            Stamp<GlobalTransform2D>(_roots2D, tick);
            Stamp<GlobalTransform>(_attached, tick);
            Stamp<GlobalTransform2D>(_attached2D, tick);
            StampCells(tick);
            _hierarchy.Dirty.Clear();
            _hierarchy.AllDirty = false;
        }

        _lastRun = tick;
        _world.AdvanceChangeTick();
    }

    private int GatherRoots<TLocal, TGlobal>(Query roots)
        where TLocal : unmanaged
        where TGlobal : unmanaged
    {
        var entities = 0;
        foreach (var view in roots)
        {
            // A global transform written by itself (the pose physics draws a body at) stays, and its children follow it.
            if (!view.HasChanged<TLocal>(_lastRun) && !view.HasChanged<TGlobal>(_lastRun) && !CellsChanged(view.Chunk) && !BodiesMove<TLocal>(view.Chunk))
                continue;
            if (_rootChunkCount == _rootChunks.Length)
                Array.Resize(ref _rootChunks, _rootChunks.Length * 2);
            _rootChunks[_rootChunkCount++] = view.Chunk;
            entities += view.Count;
        }

        return entities;
    }

    private int GatherAttached<TLocal>(Query attached)
        where TLocal : unmanaged
    {
        var entities = 0;
        foreach (var view in attached)
        {
            var changed = view.HasChanged<TLocal>(_lastRun) || CellsChanged(view.Chunk);
            _changed[view.Chunk.Id] = changed;
            if (changed)
                entities += view.Count;
        }

        return entities;
    }

    private bool CellsChanged(Chunk chunk)
    {
        var column = chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id);
        return column >= 0 && World.IsNewer(chunk.Ticks[column], _lastRun);
    }

    // Bodies of the last physics step are drawn between it and the one before, at another place every frame.
    private bool BodiesMove<TLocal>(Chunk chunk)
        where TLocal : unmanaged
    {
        var since = typeof(TLocal) == typeof(LocalTransform) ? _world.BodiesMovedSince : _world.Bodies2DMovedSince;
        if (since == 0)
            return false;
        var column = chunk.Archetype.ColumnOf(VelocityOf<TLocal>());
        return column >= 0 && World.IsNewer(chunk.Ticks[column], since);
    }

    private static int VelocityOf<TLocal>() => typeof(TLocal) == typeof(LocalTransform) ? ComponentType<BodyVelocity3D>.Id : ComponentType<BodyVelocity2D>.Id;

    private static TGlobal Between<TLocal, TGlobal, TMath>(TLocal* locals, byte* velocities, int row, float fraction)
        where TLocal : unmanaged
        where TGlobal : unmanaged
        where TMath : ITransformMath<TLocal, TGlobal>
    {
        if (typeof(TLocal) == typeof(LocalTransform))
        {
            ref readonly var velocity = ref ((BodyVelocity3D*)velocities)[row];
            return velocity.Moved ? (TGlobal)(object)GlobalTransform.From(velocity.Between(((LocalTransform*)locals)[row], fraction)) : TMath.From(locals[row]);
        }

        ref readonly var velocity2D = ref ((BodyVelocity2D*)velocities)[row];
        return velocity2D.Moved ? (TGlobal)(object)GlobalTransform2D.From(velocity2D.Between(((LocalTransform2D*)locals)[row], fraction)) : TMath.From(locals[row]);
    }

    private void Propagate(int entities, JobScheduler jobs)
    {
        var rootJobs = _rootChunkCount;
        if (entities < JobsFrom)
        {
            for (var i = 0; i < _rootChunkCount; i++)
                PlaceRoots(i);
            rootJobs = 0;
            if (_childrenChanged ? _hierarchy.Count < JobsFrom : TryPlaceFewTrees())
            {
                if (_childrenChanged)
                    PlaceTrees(0, _hierarchy.Levels[1], 1, int.MaxValue);
                return;
            }
        }

        _graph.SetChunks(0, rootJobs);
        _graph.SetChunks(1, 1);
        _graph.SetChunks(2, _hierarchy.CutCount);
        if (_graph.Run(jobs) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>Places the trees between the first and the last root that moved, unless they are many entities.</summary>
    private bool TryPlaceFewTrees()
    {
        var moved = _hierarchy.Dirty[.._hierarchy.Levels[1]];
        var first = moved.IndexOf(true);
        if (first < 0)
            return true;
        var last = moved.LastIndexOf(true) + 1;
        var firstChild = _hierarchy.FirstChild;
        var entities = 0;
        for (int start = first, end = last; start < end; (start, end) = (firstChild[start], firstChild[end]))
        {
            entities += end - start;
            if (entities >= JobsFrom)
                return false;
        }

        PlaceTrees(first, last, 1, int.MaxValue);
        return true;
    }

    /// <summary>Marks the columns changed in which a transform came out different.</summary>
    private void Stamp<TGlobal>(Query query, uint tick)
        where TGlobal : unmanaged
    {
        foreach (var view in query)
        {
            var chunk = view.Chunk;
            if (!_written[chunk.Id])
                continue;
            _written[chunk.Id] = false;
            chunk.Ticks[chunk.Archetype.ColumnOf(ComponentType<TGlobal>.Id)] = tick;
        }
    }

    private void StampCells(uint tick)
    {
        foreach (var chunk in _rootChunks.AsSpan(0, _firstChunk2D))
        {
            if (!_cellsWritten[chunk.Id])
                continue;
            _cellsWritten[chunk.Id] = false;
            chunk.Ticks[chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id)] = tick;
            chunk.Ticks[chunk.Archetype.ColumnOf(ComponentType<LocalTransform>.Id)] = tick;
        }

        foreach (var view in _attachedCells)
        {
            var chunk = view.Chunk;
            if (!_cellsWritten[chunk.Id])
                continue;
            _cellsWritten[chunk.Id] = false;
            chunk.Ticks[chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id)] = tick;
        }
    }

    /// <summary>Entities whose transforms are far from the middle of their cell go to the one they are in.</summary>
    private void TakeIntoCells(Chunk chunk, LocalTransform* locals)
    {
        // A node's position is relative to its World3D's origin cell, and stays what was set.
        if (chunk.Archetype.Has(ComponentType<NodeLink>.Id))
            return;
        var cells = (WorldCell*)(chunk.Data + chunk.Offsets[chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id)]);
        var moved = false;
        for (var i = 0; i < chunk.Count; i++)
            moved |= cells[i].TakeIn(ref locals[i].Translation, WorldCell.Reach);
        if (moved)
            _cellsWritten[chunk.Id] = true;
    }

    private void PlaceRoots(int index)
    {
        if (index < _firstChunk2D)
            PlaceRoots<LocalTransform, GlobalTransform, Math3D>(_rootChunks[index]);
        else
            PlaceRoots<LocalTransform2D, GlobalTransform2D, Math2D>(_rootChunks[index]);
    }

    private void PlaceRoots<TLocal, TGlobal, TMath>(Chunk chunk)
        where TLocal : unmanaged
        where TGlobal : unmanaged
        where TMath : ITransformMath<TLocal, TGlobal>
    {
        var archetype = chunk.Archetype;
        var localColumn = archetype.ColumnOf(ComponentType<TLocal>.Id);
        var locals = (TLocal*)(chunk.Data + chunk.Offsets[localColumn]);
        var globals = (TGlobal*)(chunk.Data + chunk.Offsets[archetype.ColumnOf(ComponentType<TGlobal>.Id)]);
        var entities = chunk.Entities;
        var dirty = _hierarchy.Dirty;
        var hasTrees = dirty.Length > 1;
        if (hasTrees && CellsChanged(chunk))
        {
            for (var i = 0; i < chunk.Count; i++)
                dirty[_hierarchy.SlotOf(entities[i])] = true;
        }

        var bodies = BodiesMove<TLocal>(chunk);
        if (!bodies && !World.IsNewer(chunk.Ticks[localColumn], _lastRun))
        {
            for (var i = 0; hasTrees && i < chunk.Count; i++)
                dirty[_hierarchy.SlotOf(entities[i])] = true;
            return;
        }

        if (typeof(TLocal) == typeof(LocalTransform) && archetype.Has(ComponentType<WorldCell>.Id))
            TakeIntoCells(chunk, (LocalTransform*)locals);

        var velocities = bodies ? chunk.Data + chunk.Offsets[archetype.ColumnOf(VelocityOf<TLocal>())] : null;
        var fraction = _world.StepFraction;
        var written = false;
        for (var i = 0; i < chunk.Count; i++)
        {
            var global = velocities != null ? Between<TLocal, TGlobal, TMath>(locals, velocities, i, fraction) : TMath.From(locals[i]);
            if (TMath.Same(global, globals[i]))
                continue;
            globals[i] = global;
            written = true;
            if (hasTrees)
                dirty[_hierarchy.SlotOf(entities[i])] = true; // slot 0 for one without children, which nobody reads
        }

        if (written)
            _written[chunk.Id] = true;
    }

    /// <summary>The levels above the one the trees are split at.</summary>
    private void PlaceTop()
    {
        if (_hierarchy.SplitLevel > 0)
            PlaceTrees(0, _hierarchy.Levels[1], 1, _hierarchy.SplitLevel);
    }

    /// <summary>
    /// Places the descendants of the slots from <paramref name="start"/> to <paramref name="end"/>, which are placed already,
    /// on the levels <paramref name="level"/> to <paramref name="last"/>.
    /// </summary>
    private void PlaceTrees(int start, int end, int level, int last)
    {
        var slots = _hierarchy.Slots;
        var firstChild = _hierarchy.FirstChild;
        var dirty = _hierarchy.Dirty;
        var all = _hierarchy.AllDirty;
        var cells = _hierarchy.Cells;
        for (; level <= last; level++)
        {
            if (!_childrenChanged)
            {
                // Only what hangs from a changed transform can change.
                while (start < end && !dirty[start])
                    start++;
                while (start < end && !dirty[end - 1])
                    end--;
            }

            (start, end) = (firstChild[start], firstChild[end]);
            if (start == end)
                return;

            var parent = -1;
            var parentGlobal = GlobalTransform.Identity;
            var parentGlobal2D = Math2D.Identity;
            var parentDirty = false;
            var parentCell = default(WorldCell);
            for (var i = start; i < end; i++)
            {
                ref readonly var slot = ref slots[i];
                if (slot.Parent != parent)
                {
                    parent = slot.Parent;
                    parentDirty = all || (parent != 0 && dirty[parent]);
                    ref readonly var above = ref slots[parent];
                    if (above.Is2D)
                        (parentGlobal, parentGlobal2D) = (GlobalTransform.Identity, *(GlobalTransform2D*)above.Global);
                    else
                        (parentGlobal, parentGlobal2D) = (above.Global == null ? GlobalTransform.Identity : *(GlobalTransform*)above.Global, Math2D.Identity);
                    if (!cells.IsEmpty)
                        parentCell = level > 1 ? cells[parent].Value : CellOf(cells[parent]);
                }

                if (!parentDirty && !_changed[slot.Chunk])
                    continue;
                if (!cells.IsEmpty)
                    FollowCell(ref cells[i], parent == 0 ? CellOf(cells[i]) : parentCell, slot.Chunk, ref dirty[i]);
                if (slot.Local == null)
                    continue;
                if (!(slot.Is2D
                    ? Place<LocalTransform2D, GlobalTransform2D, Math2D>(slot, parentGlobal2D)
                    : Place<LocalTransform, GlobalTransform, Math3D>(slot, parentGlobal)))
                {
                    continue;
                }

                dirty[i] = true;
                if (!_written[slot.Chunk])
                    _written[slot.Chunk] = true;
            }
        }
    }

    private static WorldCell CellOf(in Hierarchy.CellSlot slot) => slot.Column == null ? default : *slot.Column;

    /// <summary>Gives an attached entity the cell of its root, for its component and for its children.</summary>
    private void FollowCell(ref Hierarchy.CellSlot slot, WorldCell cell, int chunk, ref bool dirty)
    {
        if (slot.Value != cell)
        {
            slot.Value = cell;
            dirty = true;
        }

        if (slot.Column == null || *slot.Column == cell)
            return;
        *slot.Column = cell;
        if (!_cellsWritten[chunk])
            _cellsWritten[chunk] = true;
    }

    /// <summary>Works out one attached entity's place; false when it is where it was.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Place<TLocal, TGlobal, TMath>(in Hierarchy.Slot slot, in TGlobal parent)
        where TLocal : unmanaged
        where TGlobal : unmanaged
        where TMath : ITransformMath<TLocal, TGlobal>
    {
        var global = TMath.Combine(parent, TMath.From(*(TLocal*)slot.Local));
        if (TMath.Same(global, *(TGlobal*)slot.Global))
            return false;
        *(TGlobal*)slot.Global = global;
        return true;
    }

    private sealed class RootsJob(TransformPropagation propagation) : IJobChunk
    {
        public void Execute(int chunk, int thread) => propagation.PlaceRoots(chunk);
    }

    private sealed class TopJob(TransformPropagation propagation) : IJobChunk
    {
        public void Execute(int chunk, int thread) => propagation.PlaceTop();
    }

    private sealed class TreesJob(TransformPropagation propagation) : IJobChunk
    {
        public void Execute(int chunk, int thread) => propagation.PlaceTrees(
            propagation._hierarchy.Cuts[chunk], propagation._hierarchy.Cuts[chunk + 1], propagation._hierarchy.SplitLevel + 1, int.MaxValue);
    }
}
