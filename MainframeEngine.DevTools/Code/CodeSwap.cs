using System.Reflection;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>What a swap did.</summary>
/// <param name="Systems">Systems that run the new code.</param>
/// <param name="Entities">Entities whose components were converted.</param>
/// <param name="Objects">Objects that were made again.</param>
/// <param name="Notes">What was added, and what was lost.</param>
internal sealed record CodeSwapResult(int Systems, int Entities, int Objects, IReadOnlyList<string> Notes);

/// <summary>
/// Puts a new build of a game's assemblies in the place of the running one, and keeps the world (docs/tools/code-reload.md, ADR 0442). Entities stay who they are; their components,
/// the world's resources and the objects of the game become those of the new code. The game's setup does not run again. What can go wrong is tried first: then nothing has
/// changed when <see cref="Apply"/> throws an <see cref="InvalidOperationException"/>.
/// </summary>
internal sealed class CodeSwap
{
    // Where the engine keeps objects of a game that are not in its tree.
    private static readonly Type[] s_statics =
    [
        typeof(ResourceLoader), typeof(Localization.Tr), typeof(UiServer), typeof(UI.Rml.RmlCore), typeof(CrashReporter), typeof(CrashContext), typeof(Log), typeof(EntityScene), typeof(TypeRegistry),
    ];

    private readonly SceneTree _tree;
    private readonly object[] _roots;
    private readonly TypeSwap _types;
    private readonly ObjectSwap _objects;
    private readonly HashSet<string> _notes = new(StringComparer.Ordinal);
    private SystemChanges _systems = null!; // of Plan, as are these
    private Dictionary<int, ComponentSwap> _components = null!;
    private Action<World>[] _resources = null!;

    private CodeSwap(SceneTree tree, IReadOnlyDictionary<Assembly, Assembly> assemblies, object[] roots)
    {
        (_tree, _roots, _types) = (tree, roots, new TypeSwap(assemblies));
        _objects = new ObjectSwap(_types, _notes);
    }

    /// <summary>Swaps the assemblies, between two frames.</summary>
    /// <param name="tree">The running tree.</param>
    /// <param name="old">The running ones.</param>
    /// <param name="load">Loads the new one for an old one. Not to be done before: the engine registers the types of any assembly it comes across.</param>
    /// <param name="roots">Objects besides the tree that may lead to those of the game.</param>
    /// <exception cref="InvalidOperationException">The new code cannot take over. The old one runs on.</exception>
    public static CodeSwapResult Apply(SceneTree tree, IReadOnlyList<Assembly> old, Func<Assembly, Assembly> load, params object[] roots)
    {
        if (tree.IsLoading)
            throw new InvalidOperationException("A scene is loading.");
        var replicated = ReplicationRegistry.Components.Where(component => old.Contains(component.Type.Assembly)).ToArray();
        if (replicated.Length > 0 && tree.Servers.Get<MultiplayerApi>() is { Mode: not MultiplayerMode.Offline })
            throw new InvalidOperationException("The game is in a network session, whose peers have agreed on the components of the old code.");
        Jobs.CompleteAll();
        tree.World.Streaming.WaitForWorkers();

        var infos = TypeRegistry.All.Where(info => old.Contains(info.Type.Assembly)).ToArray();
        var schemas = ComponentSchemas.All.Where(schema => old.Contains(schema.Type.Assembly)).ToArray();
        foreach (var assembly in old)
        {
            TypeRegistry.Withdraw(assembly);
            ReplicationRegistry.UnregisterAssembly(assembly);
        }

        var assemblies = new Dictionary<Assembly, Assembly>();
        CodeSwap? swap = null;
        try
        {
            foreach (var assembly in old)
                assemblies[assembly] = load(assembly);
            foreach (var assembly in assemblies.Values)
                TypeRegistry.EnsureRegistered(assembly);
            swap = new CodeSwap(tree, assemblies, roots);
            swap.Plan(schemas);
        }
        catch (Exception e)
        {
            swap?._objects.Components.Dispose();
            foreach (var assembly in assemblies.Values)
            {
                TypeRegistry.UnregisterAssembly(assembly);
                ReplicationRegistry.UnregisterAssembly(assembly);
            }

            foreach (var info in infos)
                TypeRegistry.Register(info);
            foreach (var schema in schemas)
                ComponentSchemas.Register(schema);
            foreach (var component in replicated)
                ReplicationRegistry.Register(component);
            if (e is InvalidOperationException)
                throw;
            throw new InvalidOperationException((e is TargetInvocationException or TypeInitializationException ? e.InnerException : null)?.Message ?? e.Message, e);
        }

        try
        {
            return swap.Commit();
        }
        catch (Exception e)
        {
            throw new NotSupportedException($"The reload stopped half-way, and the game cannot go on: {e.Message}", e); // a mistake in here, never of the game's code
        }
    }

    private void Plan(ComponentSchema[] before)
    {
        _systems = PlanSystems();
        _resources = PlanResources(_systems.Added.Concat(_systems.Replaced.Select(static pair => pair.New)));
        _components = PlanComponents(before);
    }

    private CodeSwapResult Commit()
    {
        var (systems, components, resources) = (_systems, _components, _resources);
        var schedules = _tree.Schedules;
        var world = _tree.World;
        var entities = 0;
        _objects.Visited = value =>
        {
            if (value is World other)
                entities += other.Swap(components);
            else if (value is Prefab prefab)
                prefab.Swap(components);
        };

        foreach (var system in systems.Removed)
            schedules.Take(system);
        var taken = systems.Replaced.ConvertAll(pair => (pair.New, Before: schedules.Take(pair.Old)));
        foreach (var (old, next) in systems.Replaced)
            CarrySystem(old, next);
        CarryStatics();
        CarryResources(world);
        _objects.Follow(_tree);
        foreach (var root in _roots)
            _objects.Follow(root);
        foreach (var table in ResourceTables.All)
            _objects.Follow(table);
        foreach (var field in s_statics.SelectMany(static type => type.GetFields(TypeSwap.Declared)).Where(static field => field is { IsStatic: true, IsLiteral: false }))
        {
            var before = field.GetValue(null);
            if (before is null)
                continue;
            _objects.Follow(before);
            if (!field.IsInitOnly && _objects.Successor(before) is var after && !ReferenceEquals(before, after) && !field.FieldType.IsValueType)
                field.SetValue(null, after);
        }

        _objects.Finish();
        foreach (var create in resources)
            create(world);
        foreach (var (system, before) in Enumerable.Reverse(taken))
            schedules.Put(system, before, _objects.Successor);
        foreach (var system in systems.Added)
            schedules.Add(system);
        foreach (var assembly in _types.Old)
            ComponentRegistry.Forget(assembly);
        _objects.Components.Dispose();
        return new CodeSwapResult(systems.Replaced.Count + systems.Added.Count, entities, _objects.Count, [.. _notes.Order(StringComparer.Ordinal)]);
    }

    // ── Systems ──────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record SystemChanges(List<(EcsSystem Old, EcsSystem New)> Replaced, List<EcsSystem> Added, List<EcsSystem> Removed);

    private SystemChanges PlanSystems()
    {
        var changes = new SystemChanges([], [], []);
        var kept = new List<EcsSystem>();
        var classes = new HashSet<string>(StringComparer.Ordinal); // those with a system in the schedules
        foreach (var system in _tree.Schedules.Systems)
        {
            var type = system.GetType();
            if (!_types.Involves(type))
            {
                kept.Add(system);
                continue;
            }

            if (type.DeclaringType is { } declaring)
                classes.Add(declaring.FullName!);
            if (_types.Map(type) is { IsAbstract: false } next)
            {
                changes.Replaced.Add((system, Create(next)));
            }
            else
            {
                changes.Removed.Add(system);
                _notes.Add($"system {system.Name} is gone");
            }
        }

        foreach (var type in _types.New.SelectMany(static assembly => assembly.GetTypes()))
        {
            // What the setup left out before, it would leave out now.
            if (type.IsAbstract || type.ContainsGenericParameters || !type.IsSubclassOf(typeof(EcsSystem)) || _types.Old.Any(assembly => assembly.GetType(type.FullName!) is not null))
                continue;
            if (type.DeclaringType is { } declaring && !classes.Contains(declaring.FullName!) && _types.Old.Any(assembly => assembly.GetType(declaring.FullName!) is not null))
            {
                _notes.Add($"{type.FullName!.Replace('+', '.')} is new, but the game's setup did not add the systems of {declaring.Name}: it takes a restart");
                continue;
            }

            var system = Create(type);
            changes.Added.Add(system);
            _notes.Add($"system {system.Name} is new");
        }

        Schedules.Check([.. kept, .. changes.Replaced.Select(static pair => pair.New), .. changes.Added]);
        return changes;
    }

    internal static EcsSystem Create(Type type) =>
        type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, []) is { } constructor
            ? (EcsSystem)constructor.Invoke(null)
            : throw new InvalidOperationException($"System {type.FullName} has no constructor without parameters: only the game's setup can make it, which takes a restart.");

    // Fields of a system written by hand. What the generator puts in one is fetched again.
    private void CarrySystem(EcsSystem old, EcsSystem next)
    {
        _objects.Replace(old, next);
        for (var type = old.GetType(); type != typeof(EcsSystem); type = type.BaseType!)
        {
            foreach (var field in type.GetFields(TypeSwap.Declared).Where(static field => !field.IsStatic && !IsFetched(field.FieldType)))
            {
                if (FindField(next.GetType(), field.Name) is { } match)
                    _objects.Carry(field, old, match, next);
            }
        }

        static FieldInfo? FindField(Type? type, string name)
        {
            for (; type is not null && type != typeof(EcsSystem); type = type.BaseType)
            {
                if (type.GetField(name, TypeSwap.Declared) is { IsStatic: false } field)
                    return field;
            }

            return null;
        }
    }

    /// <summary>Whether the generator puts fields of this type in a system, which it fills before each run.</summary>
    internal static bool IsFetched(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() is var definition && (definition == typeof(Res<>) || definition == typeof(ResMut<>) || definition == typeof(EventCursor<>));

    // ── Components and resources ─────────────────────────────────────────────────────────────────────────────────

    private Dictionary<int, ComponentSwap> PlanComponents(ComponentSchema[] before)
    {
        var swaps = new Dictionary<int, ComponentSwap>();
        for (var id = ComponentRegistry.Count - 1; id >= 0; id--)
        {
            var type = ComponentRegistry.Info(id).Type;
            if (type != typeof(void) && _types.Involves(type))
            {
                var schema = Array.Find(before, schema => schema.Type == type);
                swaps[id] = _objects.Components.Swap(id, schema, _types.Map(type) is { } next ? ComponentSchemas.Find(next) : null);
            }
        }

        return swaps;
    }

    private Action<World>[] PlanResources(IEnumerable<EcsSystem> systems)
    {
        var world = _tree.World;
        var has = new HashSet<Type>();
        for (var id = 0; id < world.ResourceCells.Length; id++)
        {
            if (world.ResourceCells[id] is not null && _types.Map(ResourceTypes.Type(id)) is { } type)
                has.Add(type);
        }

        var created = new List<Action<World>>();
        foreach (var system in systems)
        {
            foreach (var id in system.Access.ResourceReads.Concat(system.Access.ResourceWrites))
            {
                var type = ResourceTypes.Type(id);
                if ((type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Events<>)) || !has.Add(type))
                    continue;
                if (!type.IsValueType && (type.IsAbstract || type.GetConstructor([]) is null))
                    throw new InvalidOperationException($"System {system.Name} uses the resource {type.Name}, which the world does not have: the game's setup has to set it, which takes a restart.");
                var cell = Activator.CreateInstance(typeof(ResourceCell<>).MakeGenericType(type))!;
                cell.GetType().GetField(nameof(ResourceCell<int>.Value))!.SetValue(cell, Activator.CreateInstance(type));
                created.Add(target => target.SetResourceCell(id, cell));
                _notes.Add($"resource {type.Name} is new, and was made with its default values");
            }
        }

        return [.. created];
    }

    private void CarryResources(World world)
    {
        for (var id = world.ResourceCells.Length - 1; id >= 0; id--)
        {
            if (world.ResourceCells[id] is not { } cell || ResourceTypes.Type(id) is var type && !_types.Involves(type))
                continue;
            world.SetResourceCell(id, null);
            if (_types.Map(type) is not { } next)
                _notes.Add($"resource {type.Name} is gone");
            else if (_objects.Successor(cell) is { } successor)
                world.SetResourceCell((int)typeof(ResourceType<>).MakeGenericType(next).GetField(nameof(ResourceType<int>.Id))!.GetValue(null)!, successor);
        }
    }

    // ── Statics ──────────────────────────────────────────────────────────────────────────────────────────────────

    private void CarryStatics()
    {
        foreach (var type in _types.Old.SelectMany(static assembly => assembly.GetTypes()))
        {
            if (type.ContainsGenericParameters || TypeSwap.IsCompilerGenerated(type) || _types.Map(type) is not { } next)
                continue;
            foreach (var field in type.GetFields(TypeSwap.Declared).Where(static field => field is { IsStatic: true, IsLiteral: false } && !field.FieldType.IsPointer && !field.FieldType.IsByRefLike))
            {
                if (field.IsDefined(typeof(ThreadStaticAttribute), inherit: false) || next.GetField(field.Name, TypeSwap.Declared) is not { IsStatic: true, IsLiteral: false } match)
                    continue;
                try
                {
                    _objects.Carry(field, null, match, null);
                }
                catch (Exception e) when (e is TypeInitializationException or TargetInvocationException)
                {
                    _notes.Add($"the statics of {type.Name} start again: {e.InnerException?.Message}");
                    break;
                }
            }
        }
    }
}
