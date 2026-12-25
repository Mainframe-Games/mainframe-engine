namespace MainframeEngine.Ecs;

/// <summary>The id of resource type <typeparamref name="T"/> in this process, assigned at first use.</summary>
/// <typeparam name="T">The resource type.</typeparam>
internal static class ResourceType<T>
{
    public static readonly int Id = ResourceTypes.Next(typeof(T));

    /// <summary>What it leads to is read while a frame is recorded: only after <see cref="RenderLane.Join"/> may one have it.</summary>
    public static readonly bool IsDrawn = ResourceTypes.IsDrawn(typeof(T));
}

internal static class ResourceTypes
{
    private static readonly Lock s_lock = new();
    private static Type[] s_types = new Type[32];
    private static int s_count;

    public static int Next(Type type)
    {
        lock (s_lock)
        {
            var types = s_types;
            if (s_count == types.Length)
            {
                Array.Resize(ref types, types.Length * 2);
                Volatile.Write(ref s_types, types);
            }

            types[s_count] = type;
            return s_count++;
        }
    }

    // The engine's own classes that lead to what the renderer reads. A game's resources do not: the engine's objects that they hold
    // ask for themselves.
    public static bool IsDrawn(Type type) =>
        type == typeof(SceneEnvironment) || type == typeof(DebugLines) || type == typeof(SpineFigures)
        || type == typeof(UiPages) || type == typeof(LabelTexts) || type == typeof(Terrains) || type == typeof(LightProbeBakes);

    public static Type Type(int id) => Volatile.Read(ref s_types)[id];
}

/// <summary>Where a world keeps one resource, so <see cref="Res{T}"/> can hand out references to it.</summary>
/// <typeparam name="T">The resource type.</typeparam>
internal sealed class ResourceCell<T>
{
    public T Value = default!;
}

/// <summary>
/// A system's read access to a world resource: one value of type <typeparamref name="T"/> per world, for data that
/// belongs to no entity (the frame's time, settings, a spatial index). Systems that only read a resource run together.
/// </summary>
/// <typeparam name="T">The resource type.</typeparam>
public readonly struct Res<T>
{
    private readonly ResourceCell<T> _cell;

    internal Res(ResourceCell<T> cell) => _cell = cell;

    /// <summary>The resource.</summary>
    public ref readonly T Value => ref _cell.Value;
}

/// <summary>
/// A system's write access to a world resource. A system that takes one never runs beside another system that reads
/// or writes the same resource, and its chunks run one after another on one thread.
/// </summary>
/// <typeparam name="T">The resource type.</typeparam>
public readonly struct ResMut<T>
{
    private readonly ResourceCell<T> _cell;

    internal ResMut(ResourceCell<T> cell) => _cell = cell;

    /// <summary>The resource, for reading and writing in place.</summary>
    public ref T Value => ref _cell.Value;
}

/// <content>World resources.</content>
public sealed unsafe partial class World
{
    private object?[] _resources = new object?[16];

    /// <summary>Sets the world's resource of type <typeparamref name="T"/>, replacing its value if there is one.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public void SetResource<T>(T value)
    {
        ThrowIfDisposed();
        var id = ResourceType<T>.Id;
        if (id >= _resources.Length)
            Array.Resize(ref _resources, Math.Max(id + 1, _resources.Length * 2));
        if (_resources[id] is ResourceCell<T> cell)
            cell.Value = value;
        else
            _resources[id] = new ResourceCell<T> { Value = value };
    }

    /// <summary>Whether the world has a resource of the type with this id.</summary>
    internal bool HasResource(int id) => (uint)id < (uint)_resources.Length && _resources[id] is not null;

    /// <summary>The cells of the world's resources, by the id of their type; empty places are null.</summary>
    internal ReadOnlySpan<object?> ResourceCells => _resources;

    /// <summary>Puts a cell (a <see cref="ResourceCell{T}"/>, or null for none) where the type with this id has its resource, for code reload.</summary>
    internal void SetResourceCell(int id, object? cell)
    {
        if (id >= _resources.Length)
            Array.Resize(ref _resources, Math.Max(id + 1, _resources.Length * 2));
        _resources[id] = cell;
    }

    /// <summary>True when the world has a resource of type <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public bool HasResource<T>() => ResourceType<T>.Id < _resources.Length && _resources[ResourceType<T>.Id] is not null;

    /// <summary>The world's resource of type <typeparamref name="T"/>, in place. Throws when it was never set.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public ref T Resource<T>() => ref Cell<T>().Value;

    /// <summary>Read access to the resource, as a system's parameter gets it. Throws when it was never set.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public Res<T> Res<T>() => new(Cell<T>());

    /// <summary>Write access to the resource, as a system's parameter gets it. Throws when it was never set.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public ResMut<T> ResMut<T>() => new(Cell<T>());

    private ResourceCell<T> Cell<T>()
    {
        ThrowIfDisposed();
        if (ResourceType<T>.IsDrawn)
            RenderLane.Join();
        var id = ResourceType<T>.Id;
        if (id < _resources.Length && _resources[id] is ResourceCell<T> cell)
            return cell;
        throw new InvalidOperationException(
            $"The world has no {typeof(T).Name} resource. Call world.SetResource(new {typeof(T).Name}(...)) before the systems that use it run.");
    }
}
