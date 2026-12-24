using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>A row that is on the screen.</summary>
internal sealed class EntityRow
{
    public Entity Entity { get; set; }

    public string Name { get; set; } = "";

    /// <summary>What it is, by its most telling component.</summary>
    public string Kind { get; set; } = "";

    public int Depth { get; set; }

    public bool HasChildren { get; set; }

    public bool IsExpanded { get; set; }

    public bool IsSelected { get; set; }
}

/// <summary>
/// The entities of a world as a tree of rows: those of the scene in the order of its file, then the others. A world can have half a million of them, so only
/// the rows on the screen have text, and the tree is only gone through again when entities came or went.
/// </summary>
internal sealed class EntityList(SceneTree tree)
{
    /// <summary>No more are listed; a filter looks at all of them.</summary>
    public const int MostRows = 20_000;

    // Of a game that spawns all the time.
    private static readonly ConditionalWeakTable<World, Dictionary<Entity, string>> s_given = [];

    private const float SecondsBetweenRebuilds = 0.5f;

    private readonly List<(Entity Entity, int Depth)> _rows = [];
    private readonly HashSet<Entity> _expanded = [];
    private readonly Dictionary<Archetype, (string Kind, bool Matches)> _kinds = []; // for the filter it was made with
    private World? _world;
    private uint _structure;
    private int _rebuilds;
    private float _sinceRebuild;
    private bool _dirty = true;
    private bool _reveal;
    private int _capacity = 30;
    private int _first;

    /// <summary>The rows on the screen, from <see cref="First"/> on.</summary>
    public List<EntityRow> Shown { get; } = [];

    /// <summary>All rows, with those that are scrolled out.</summary>
    public int Count => _rows.Count;

    /// <summary>Entities that would have a row, but for <see cref="MostRows"/>.</summary>
    public int Left { get; private set; }

    public Entity Selected { get; private set; }

    /// <summary>Goes up when <see cref="Shown"/> has changed.</summary>
    public int Version { get; private set; }

    /// <summary>The row at the top.</summary>
    public int First
    {
        get => _first;
        set
        {
            value = Math.Clamp(value, 0, Math.Max(0, _rows.Count - _capacity));
            if (value == _first)
                return;
            _first = value;
            Show();
        }
    }

    /// <summary>How many rows fit on the screen.</summary>
    public int Capacity
    {
        get => _capacity;
        set
        {
            value = Math.Max(1, value);
            if (value == _capacity)
                return;
            _capacity = value;
            _first = Math.Clamp(_first, 0, Math.Max(0, _rows.Count - _capacity));
            Show();
        }
    }

    /// <summary>A part of a name or of a component's name; empty for all.</summary>
    public string Filter
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            _kinds.Clear();
            _first = 0;
            Invalidate();
        }
    } = "";

    /// <summary>Goes through the tree again at the next update.</summary>
    public void Invalidate() => _dirty = true;

    public void Update(float delta)
    {
        _sinceRebuild += delta;
        var world = tree.WorldOrNull;
        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            _expanded.Clear();
            _kinds.Clear();
            _dirty = true;
        }

        if (!Selected.IsNull && world?.IsAlive(Selected) != true)
        {
            Selected = Entity.Null;
            _dirty = true;
        }

        var changed = world is not null && (world.StructureVersion != _structure || world.Hierarchy.Rebuilds != _rebuilds);
        if (_dirty || (changed && _sinceRebuild >= SecondsBetweenRebuilds))
            Rebuild();
    }

    /// <summary>Selects an entity and scrolls to it.</summary>
    public void Select(Entity entity)
    {
        if (entity == Selected)
            return;
        Selected = entity;
        if (_world is not null && !entity.IsNull)
        {
            for (var above = ParentOf(_world, entity); !above.IsNull; above = ParentOf(_world, above))
                _expanded.Add(above);
        }

        _reveal = true;
        _dirty = true;
    }

    /// <summary>Selects what a click on a row names, and leaves the list where it is.</summary>
    public void SelectRow(int row)
    {
        if ((uint)row >= (uint)Shown.Count)
            return;
        Selected = Shown[row].Entity;
        _dirty = true;
    }

    /// <summary>Shows or hides what is attached to the entity of a row.</summary>
    public void ToggleRow(int row)
    {
        if ((uint)row >= (uint)Shown.Count || !Shown[row].HasChildren)
            return;
        if (!_expanded.Remove(Shown[row].Entity))
            _expanded.Add(Shown[row].Entity);
        _dirty = true;
    }

    /// <summary>What an entity is attached to; null for a root, and when that is gone.</summary>
    public static Entity ParentOf(World world, Entity entity) =>
        world.TryGet<Parent>(entity, out var parent) && world.IsAlive(parent.Value) ? parent.Value : Entity.Null;

    // ── The tree ───────────────────────────────────────────────────────────────

    private void Rebuild()
    {
        (_dirty, _sinceRebuild) = (false, 0f);
        _rows.Clear();
        Left = 0;
        if (_world is { } world)
        {
            _structure = world.StructureVersion;
            _rebuilds = world.Hierarchy.Rebuilds;
            _expanded.RemoveWhere(entity => !world.IsAlive(entity));
            var scene = world.HasResource<SceneEntities>() ? world.Resource<SceneEntities>() : SceneEntities.None;
            foreach (var entity in scene.All)
            {
                if (world.IsAlive(entity))
                    AddRoot(world, entity, scene.NameOf(entity));
            }

            foreach (var archetype in world.Archetypes)
            {
                // A filter that has nothing against a set of components has no need to ask each entity: only those of the scene have names.
                if (archetype.EntityCount == 0 || (Filter.Length > 0 && !KindOf(archetype).Matches))
                    continue;
                for (var i = 0; i < archetype.ChunkCount; i++)
                {
                    foreach (var entity in new ChunkView(archetype.Chunks[i], world.ChangeTick).Entities)
                    {
                        if (scene.NameOf(entity).Length == 0)
                            AddRoot(world, entity, "");
                    }
                }
            }
        }

        _first = Math.Clamp(_first, 0, Math.Max(0, _rows.Count - _capacity));
        if (_reveal)
            Reveal();
        Show();
    }

    // With a filter every entity that matches is a row of its own.
    private void AddRoot(World world, Entity entity, string name)
    {
        if (EntitySwitch.IsHidden(world, entity))
            return;
        if (Filter.Length == 0)
        {
            if (ParentOf(world, entity).IsNull)
                Add(world, entity, 0);
        }
        else if (name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || KindOf(world.Locate(entity, out _).Archetype).Matches)
        {
            AddRow(entity, 0);
        }
    }

    private void Add(World world, Entity entity, int depth)
    {
        AddRow(entity, depth);
        if (_expanded.Count == 0 || !_expanded.Contains(entity))
            return;
        foreach (var child in world.Hierarchy.ChildrenOf(entity))
        {
            if (world.IsAlive(child))
                Add(world, child, depth + 1);
        }
    }

    private void AddRow(Entity entity, int depth)
    {
        if (_rows.Count < MostRows || entity == Selected)
            _rows.Add((entity, depth));
        else
            Left++;
    }

    private void Reveal()
    {
        _reveal = false;
        var row = -1;
        var rows = CollectionsMarshal.AsSpan(_rows);
        for (var i = 0; i < rows.Length && row < 0; i++)
        {
            if (rows[i].Entity == Selected)
                row = i;
        }

        if (row >= 0 && (row < _first || row >= _first + _capacity))
            _first = Math.Clamp(row - (_capacity / 2), 0, Math.Max(0, _rows.Count - _capacity));
    }

    // ── The rows on the screen ─────────────────────────────────────────────────

    private void Show()
    {
        Version++;
        var count = Math.Min(_capacity, _rows.Count - _first);
        while (Shown.Count > count)
            Shown.RemoveAt(Shown.Count - 1);
        while (Shown.Count < count)
            Shown.Add(new EntityRow());
        if (_world is not { } world)
            return;
        for (var i = 0; i < count; i++)
        {
            var (entity, depth) = _rows[_first + i];
            var alive = world.IsAlive(entity); // the list can be half a second old
            var row = Shown[i];
            row.Entity = entity;
            row.Name = NameOf(world, entity);
            row.Kind = alive ? KindOf(world.Locate(entity, out _).Archetype).Kind : "";
            row.Depth = depth;
            row.HasChildren = alive && Filter.Length == 0 && !world.Hierarchy.ChildrenOf(entity).IsEmpty;
            row.IsExpanded = row.HasChildren && _expanded.Contains(entity);
            row.IsSelected = entity == Selected;
        }
    }

    /// <summary>What the scene calls an entity, else its number.</summary>
    public static string NameOf(World world, Entity entity) => GivenNames(world).TryGetValue(entity, out var given) ? given
        : WorldInspector.NameOf(world, entity) is { Length: > 0 } name ? name : entity.ToString();

    /// <summary>What was pasted has no name in the scene yet. It gets the one that it will have in the file.</summary>
    public static Dictionary<Entity, string> GivenNames(World world) => s_given.GetOrCreateValue(world);

    /// <summary>The component that says most about an entity.</summary>
    public string KindOf(World world, Entity entity) => KindOf(world.Locate(entity, out _).Archetype).Kind;

    private (string Kind, bool Matches) KindOf(Archetype archetype)
    {
        if (_kinds.TryGetValue(archetype, out var known))
            return known;
        var (kind, best, matches) = ("", int.MaxValue, false);
        foreach (var id in archetype.Ids)
        {
            var type = ComponentRegistry.Info(id).Type;
            matches |= Filter.Length > 0 && type.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase);
            var rank = RankOf(type);
            if (rank < best || (rank == best && string.CompareOrdinal(type.Name, kind) < 0))
                (kind, best) = (type.Name, rank);
        }

        return _kinds[archetype] = (best < Placed ? kind : "", matches); // one that is only a place has no kind
    }

    // The game's own components say most, then what the engine shows or simulates, last where it is.
    private static int RankOf(Type type)
    {
        if (type.Assembly != typeof(World).Assembly)
            return 0;
        var told = Array.IndexOf(s_telling, type);
        if (told >= 0)
            return 1 + told;
        return Array.IndexOf(s_common, type) >= 0 ? Placed : 500;
    }

    private const int Placed = 1000;

    private static readonly Type[] s_telling = [typeof(CameraView), typeof(Character3D), typeof(MeshInstance), typeof(MultiMeshInstance), typeof(Body3D)];

    private static readonly Type[] s_common =
    [
        typeof(LocalTransform), typeof(GlobalTransform), typeof(LocalTransform2D), typeof(GlobalTransform2D), typeof(Parent), typeof(WorldCell),
    ];
}
