namespace MainframeEngine.Ecs;

/// <summary>
/// Which entities hang from which, worked out from the <see cref="Parent"/> components (docs/engine/transforms.md#hierarchy). It
/// is an index, not a component: every entity with a parent or children has a slot, level by level from the roots down and
/// next to its siblings, so that going down a tree is one pass over contiguous slots. <see cref="Update"/> builds it again
/// only when an entity was attached, detached or despawned; a row that moved only has its slot pointed at its new place.
/// </summary>
public sealed unsafe class Hierarchy
{
    private readonly World _world;
    private readonly Query _children;

    // By entity index: its slot, 0 when it has none. Slot 0 stands for "no parent": the children of dead entities hang from it.
    private int[] _slotOf = new int[256];

    private Entity[] _entities = new Entity[1];
    private Slot[] _slots = new Slot[1];
    private int[] _firstChild = new int[2];
    private bool[] _dirty = new bool[1];
    private CellSlot[] _cells = []; // like _slots, but only once an entity of the index has a WorldCell
    private int[] _levels = [0, 1]; // where each level starts, and the end
    private int _levelCount = 1;
    private int _count = 1;
    private int _attached; // slots of entities with a Parent
    private uint _structure;
    private ulong _seen; // the change tick of the last Update

    // Scratch of a rebuild: one entry per node, 0 for "no parent".
    private Entity[] _nodes = new Entity[1];
    private int[] _parentOfNode = new int[1];
    private int[] _slotOfNode = new int[1];
    private int[] _firstOfNode = new int[2];
    private int[] _sorted = new int[1];
    private int[] _nodeOfSlot = new int[1];

    internal Hierarchy(World world)
    {
        _world = world;
        _children = world.Query<Parent>();
    }

    /// <summary>Entities that have a parent or children, as of the last <see cref="Update"/>.</summary>
    public int Count => _count - 1;

    /// <summary>How deep the deepest entity is: 0 when none has a parent, 1 for children of roots.</summary>
    public int Depth => _levelCount - 1;

    /// <summary>How often the index was built again, for tests and tools.</summary>
    internal int Rebuilds { get; private set; }

    /// <summary>The level the trees are cut into jobs at; one thread goes through it and those above first.</summary>
    internal int SplitLevel { get; private set; }

    internal ReadOnlySpan<Slot> Slots => _slots.AsSpan(0, _count);

    internal ReadOnlySpan<int> Levels => _levels.AsSpan(0, _levelCount + 1);

    /// <summary>Where the children of slot <c>i</c> start; those of <c>i + 1</c> follow them.</summary>
    internal ReadOnlySpan<int> FirstChild => _firstChild.AsSpan(0, _count + 1);

    /// <summary>By slot: its global transform changed and those of its children must follow.</summary>
    internal Span<bool> Dirty => _dirty.AsSpan(0, _count);

    /// <summary>By slot: the world cells; empty in a world without them.</summary>
    internal Span<CellSlot> Cells => _cells.AsSpan(0, Math.Min(_cells.Length, _count));

    /// <summary>The index was built again, or an entity got or lost its transforms or cell, since the last propagation: every attached entity has to be worked out.</summary>
    internal bool AllDirty { get; set; }

    /// <summary>Where the trees are cut into jobs: slots of <see cref="SplitLevel"/>, <see cref="CutCount"/> + 1 of them.</summary>
    internal int[] Cuts { get; private set; } = new int[2];

    internal int CutCount { get; private set; }

    /// <summary>
    /// The entities whose <see cref="Parent"/> is <paramref name="entity"/>, in no promised order, as of the last
    /// <see cref="Update"/> (the end of <see cref="Schedule.PostUpdate"/> does one). Valid until the next.
    /// </summary>
    public ReadOnlySpan<Entity> ChildrenOf(Entity entity)
    {
        var slot = SlotOf(entity);
        return slot == 0 ? default : _entities.AsSpan(_firstChild[slot], _firstChild[slot + 1] - _firstChild[slot]);
    }

    /// <summary>Despawns the entity and everything attached to it, directly or not. Brings the index up to date first.</summary>
    public void Despawn(Entity entity)
    {
        _world.ThrowIfIterating();
        Update();
        DespawnTree(entity);
    }

    /// <summary>Despawns those of the entities that are still alive, with everything attached to them.</summary>
    internal void Despawn(ReadOnlySpan<Entity> entities)
    {
        _world.ThrowIfIterating();
        Update(); // once: despawning leaves the index as it was
        foreach (var entity in entities)
        {
            if (_world.IsAlive(entity))
                DespawnTree(entity);
        }
    }

    private void DespawnTree(Entity entity)
    {
        var slot = SlotOf(entity);
        _world.Despawn(entity);
        if (slot == 0)
            return;

        // The descendants are one contiguous run on every level.
        var (start, end) = (_firstChild[slot], _firstChild[slot + 1]);
        while (start < end)
        {
            for (var i = start; i < end; i++)
            {
                if (_world.IsAlive(_entities[i]))
                    _world.Despawn(_entities[i]);
            }

            (start, end) = (_firstChild[start], _firstChild[end]);
        }
    }

    /// <summary>
    /// Takes up what was attached, detached, spawned and despawned since the last call. On the world's thread; next to
    /// nothing when nothing was. Throws when entities are attached to each other in a circle.
    /// </summary>
    public void Update()
    {
        var structure = _world.StructureVersion;
        var moved = structure != _structure;
        if (IsOutdated(moved))
            Rebuild();
        else if (moved)
            FollowMovedRows();

        _structure = structure;
        _seen = _world.ChangeTick;
        _world.AdvanceChangeTick();
    }

    /// <summary>The entity's slot, 0 when it has none.</summary>
    internal int SlotOf(Entity entity)
    {
        var slot = (uint)entity.Index < (uint)_slotOf.Length ? _slotOf[entity.Index] : 0;
        return slot != 0 && _entities[slot] == entity ? slot : 0;
    }

    private bool IsOutdated(bool moved)
    {
        // An entity that was attached shows up in a changed chunk, one that is gone in the count.
        if (moved)
        {
            if (_children.EntityCount != _attached)
                return true;
            foreach (var root in _entities.AsSpan(1, _levels[1] - 1))
            {
                if (!_world.IsAlive(root))
                    return true;
            }
        }

        foreach (var chunk in _children)
        {
            if (!chunk.HasChanged<Parent>(_seen))
                continue;
            var entities = chunk.Entities;
            var parents = chunk.ReadColumn<Parent>();
            for (var i = 0; i < entities.Length; i++)
            {
                var slot = SlotOf(entities[i]);
                if (slot == 0 || slot < _levels[1])
                    return true;
                var parent = _slots[slot].Parent;
                if (parent == 0 ? _world.IsAlive(parents[i].Value) : _entities[parent] != parents[i].Value)
                    return true;
            }
        }

        return false;
    }

    private void Rebuild()
    {
        Rebuilds++;
        AllDirty = true;
        foreach (var entity in _entities.AsSpan(1, _count - 1))
            _slotOf[entity.Index] = 0;
        _count = 1;
        _attached = 0; // so that a throw below leaves an index that is outdated, not one that is wrong
        _levels[1] = 1;
        _levelCount = 1;
        _firstChild[0] = _firstChild[1] = 1;
        CutCount = 0;
        if (_slotOf.Length < _world.IndexCount)
            Array.Resize(ref _slotOf, Math.Max(_world.IndexCount, _slotOf.Length * 2));

        // Every attached entity is a node, then every parent that is not attached itself. _slotOf holds node numbers meanwhile.
        var attached = _children.EntityCount;
        GrowNodes((attached * 2) + 1); // a root has at least one child
        var nodes = 1;
        foreach (var chunk in _children)
        {
            foreach (var entity in chunk.Entities)
            {
                _slotOf[entity.Index] = nodes;
                _nodes[nodes++] = entity;
            }
        }

        var node = 1;
        foreach (var chunk in _children)
        {
            foreach (ref readonly var parent in chunk.ReadColumn<Parent>())
            {
                var entity = parent.Value;
                var above = 0;
                if (_world.IsAlive(entity))
                {
                    above = _slotOf[entity.Index];
                    if (above == 0)
                    {
                        above = _slotOf[entity.Index] = nodes;
                        _parentOfNode[nodes] = 0;
                        _nodes[nodes++] = entity;
                    }
                }

                _parentOfNode[node++] = above;
            }
        }

        // The children of every node, next to each other.
        Array.Clear(_firstOfNode, 0, nodes + 2);
        for (var i = 1; i <= attached; i++)
            _firstOfNode[_parentOfNode[i] + 2]++;
        for (var i = 2; i <= nodes + 1; i++)
            _firstOfNode[i] += _firstOfNode[i - 1];
        for (var i = 1; i <= attached; i++)
            _sorted[_firstOfNode[_parentOfNode[i] + 1]++] = i;

        // Level by level: the roots, then the children of every slot in turn.
        GrowSlots(nodes);
        _slotOfNode[0] = 0;
        _nodeOfSlot[0] = 0;
        var slots = 1;
        for (var i = attached + 1; i < nodes; i++)
            Place(i, slots++);
        _levels[1] = slots;
        var levels = 1;
        for (int start = 0, end = slots; ; levels++)
        {
            for (var slot = start; slot < end; slot++)
            {
                _firstChild[slot] = slots;
                var above = _nodeOfSlot[slot];
                for (var i = _firstOfNode[above]; i < _firstOfNode[above + 1]; i++)
                    Place(_sorted[i], slots++);
            }

            if (slots == end)
                break;
            (start, end) = (end, slots);
            if (levels + 1 == _levels.Length)
                Array.Resize(ref _levels, _levels.Length * 2);
            _levels[levels + 1] = slots;
        }

        if (slots < nodes)
            ThrowCircle(nodes, attached);

        for (var slot = 1; slot < nodes; slot++)
        {
            ref var entry = ref _slots[slot];
            var number = _nodeOfSlot[slot];
            var entity = _nodes[number];
            entry.Parent = _slotOfNode[_parentOfNode[number]];
            _entities[slot] = entity;
            _slotOf[entity.Index] = slot;
            var chunk = _world.Locate(entity, out var row);
            Point(ref entry, chunk, row);
            PointCell(slot, chunk, row);
        }

        _firstChild[slots] = slots;
        _count = slots;
        _levelCount = levels;
        _attached = attached;
        Array.Clear(_dirty, 0, slots);
        Split();

        void Place(int number, int slot)
        {
            _nodeOfSlot[slot] = number;
            _slotOfNode[number] = slot;
        }
    }

    /// <summary>Points the slots of rows that moved, or came into a chunk, at where they are now.</summary>
    private void FollowMovedRows()
    {
        foreach (var archetype in _world.Archetypes)
        {
            for (var i = 0; i < archetype.ChunkCount; i++)
            {
                var chunk = archetype.Chunks[i];
                if (!World.IsNewer(chunk.RowsTick, _seen))
                    continue;
                for (var row = 0; row < chunk.Count; row++)
                {
                    var slot = SlotOf(chunk.Entities[row]);
                    if (slot == 0)
                        continue;
                    ref var entry = ref _slots[slot];
                    var (hadPlace, was2D) = (entry.Global != null, entry.Is2D);
                    Point(ref entry, chunk, row);
                    if (PointCell(slot, chunk, row) || hadPlace != (entry.Global != null) || was2D != entry.Is2D)
                        AllDirty = true; // its children were placed as roots are, or are now
                }
            }
        }
    }

    private static void Point(ref Slot slot, Chunk chunk, int row)
    {
        slot.Chunk = chunk.Id;
        slot.Is2D = false;
        if (Point<LocalTransform, GlobalTransform>(ref slot, chunk, row))
            return;
        slot.Is2D = Point<LocalTransform2D, GlobalTransform2D>(ref slot, chunk, row);
    }

    private static bool Point<TLocal, TGlobal>(ref Slot slot, Chunk chunk, int row)
        where TLocal : unmanaged
        where TGlobal : unmanaged
    {
        var local = chunk.Archetype.ColumnOf(ComponentType<TLocal>.Id);
        var global = chunk.Archetype.ColumnOf(ComponentType<TGlobal>.Id);
        var placed = local >= 0 && global >= 0;
        slot.Local = placed ? (TLocal*)(chunk.Data + chunk.Offsets[local]) + row : null;
        slot.Global = placed ? (TGlobal*)(chunk.Data + chunk.Offsets[global]) + row : null;
        return placed;
    }

    /// <summary>Points at the entity's cell; true when it has got or lost one.</summary>
    private bool PointCell(int slot, Chunk chunk, int row)
    {
        var column = chunk.Archetype.ColumnOf(ComponentType<WorldCell>.Id);
        if (_cells.Length == 0)
        {
            if (column < 0)
                return false;
            _cells = new CellSlot[_slots.Length];
        }

        var cell = column < 0 ? null : (WorldCell*)(chunk.Data + chunk.Offsets[column]) + row;
        var had = _cells[slot].Column != null;
        _cells[slot].Column = cell;
        return had != (cell != null);
    }

    /// <summary>
    /// Cuts the trees into jobs of about the same number of slots. The descendants of neighbouring slots are neighbours on every
    /// level, so a job takes a run of slots of one level and everything below them, and no job waits for another between
    /// levels. That level is the first unless one tree is much of the whole.
    /// </summary>
    private void Split()
    {
        // Slots at and below each slot, bottom up; the scratch of the rebuild is free again.
        var weights = _slotOfNode.AsSpan(0, _count);
        weights.Fill(1);
        for (var slot = _count - 1; slot >= _levels[1]; slot--)
            weights[_slots[slot].Parent] += weights[slot];

        SplitLevel = 0;
        var best = int.MaxValue;
        for (var level = 0; level < _levelCount; level++)
        {
            var heaviest = SlotsPerJob;
            foreach (var weight in weights[_levels[level].._levels[level + 1]])
                heaviest = Math.Max(heaviest, weight);
            var cost = _levels[level + 1] + heaviest;
            if (cost < best)
                (best, SplitLevel) = (cost, level);
        }

        var (first, end) = (_levels[SplitLevel], _levels[SplitLevel + 1]);
        CutCount = 0;
        for (int slot = first, sum = 0; slot < end; slot++)
        {
            if (slot == first || sum >= SlotsPerJob)
            {
                AddCut(slot);
                sum = 0;
            }

            sum += weights[slot];
        }

        AddCut(end);
        CutCount--;

        void AddCut(int slot)
        {
            if (CutCount == Cuts.Length)
            {
                var cuts = Cuts;
                Array.Resize(ref cuts, cuts.Length * 2);
                Cuts = cuts;
            }

            Cuts[CutCount++] = slot;
        }
    }

    /// <summary>Slots a job goes through, a few tens of microseconds of work.</summary>
    private const int SlotsPerJob = 2048;

    private void ThrowCircle(int nodes, int attached)
    {
        // Every node without a slot hangs from a circle: going up from one ends in it.
        Array.Clear(_slotOfNode, 0, nodes);
        for (var slot = 0; slot < nodes; slot++)
        {
            if (slot == 0 || _nodeOfSlot[slot] != 0)
                _slotOfNode[_nodeOfSlot[slot]] = 1;
        }

        var node = 1;
        while (node <= attached && _slotOfNode[node] != 0)
            node++;
        for (var i = 0; i < nodes; i++)
            node = _parentOfNode[node];
        var circle = _nodes[node];
        for (var i = 1; i < nodes; i++)
            _slotOf[_nodes[i].Index] = 0;
        throw new InvalidOperationException($"Entity {circle} is its own ancestor: its Parent leads back to it. Give one entity of the circle another parent or none.");
    }

    private void GrowNodes(int count)
    {
        if (_nodes.Length >= count)
            return;
        count = Math.Max(count, _nodes.Length * 2);
        _nodes = new Entity[count];
        _parentOfNode = new int[count];
        _slotOfNode = new int[count];
        _sorted = new int[count];
        _nodeOfSlot = new int[count];
        _firstOfNode = new int[count + 2];
    }

    private void GrowSlots(int count)
    {
        // The node numbers of slots that a circle leaves empty are 0.
        Array.Clear(_nodeOfSlot, 0, count);
        if (_slots.Length >= count)
            return;
        count = Math.Max(count, _slots.Length * 2);
        _slots = new Slot[count];
        _entities = new Entity[count];
        _dirty = new bool[count];
        _firstChild = new int[count + 1];
        if (_cells.Length > 0)
            _cells = new CellSlot[count];
    }

    /// <summary>The world cell of one entity of the index.</summary>
    internal struct CellSlot
    {
        /// <summary>Its component; null when it has none.</summary>
        public WorldCell* Column;

        /// <summary>For an attached entity: the cell of the root it hangs from, passed on to its children.</summary>
        public WorldCell Value;
    }

    /// <summary>One entity of the index.</summary>
    internal struct Slot
    {
        /// <summary>
        /// Its <see cref="LocalTransform"/>, or its <see cref="LocalTransform2D"/> when <see cref="Is2D"/>; null when it does not have both
        /// transforms of a kind. Its children, or those of the other kind, are then placed as roots are.
        /// </summary>
        public void* Local;

        public void* Global;

        /// <summary>The slot of its parent, on the level above; 0 for none.</summary>
        public int Parent;

        /// <summary>The <see cref="Ecs.Chunk.Id"/> of the chunk its row is in.</summary>
        public int Chunk;

        public bool Is2D;
    }
}
