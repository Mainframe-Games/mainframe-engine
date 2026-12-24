namespace MainframeEngine.Ecs;

/// <summary>
/// A system's read access to component <typeparamref name="T"/> of entities other than the one it runs on: a target, a parent, one from <see cref="SceneEntities"/>
/// (docs/engine/ecs.md#other-entities). It does not say which entities the system runs on. Systems that only read a component run together.
/// </summary>
/// <typeparam name="T">The component type; not a tag.</typeparam>
public readonly struct Lookup<T>
    where T : unmanaged
{
    private readonly World _world;

    internal Lookup(World world) => _world = world;

    /// <summary>The component of <paramref name="entity"/>. Throws when it is not alive or has none.</summary>
    /// <param name="entity">The entity.</param>
    public ref readonly T this[Entity entity] => ref _world.Read<T>(entity);

    /// <summary>Whether <paramref name="entity"/> is alive and has the component.</summary>
    /// <param name="entity">Any handle.</param>
    public bool Has(Entity entity) => _world.IsAlive(entity) && _world.Has<T>(entity);

    /// <summary>Copies the component of <paramref name="entity"/> out; false when it is not alive or has none.</summary>
    /// <param name="entity">Any handle.</param>
    /// <param name="value">The component, or <c>default</c>.</param>
    public bool TryGet(Entity entity, out T value) => _world.TryGet(entity, out value);
}

/// <summary>
/// As <see cref="Lookup{T}"/>, for writing too. A system that takes one never runs beside another that reads or writes <typeparamref name="T"/>, and its chunks run one after
/// another on one thread.
/// </summary>
/// <typeparam name="T">The component type; not a tag.</typeparam>
public readonly struct LookupMut<T>
    where T : unmanaged
{
    private readonly World _world;

    internal LookupMut(World world) => _world = world;

    /// <summary>The component of <paramref name="entity"/>, for reading and writing in place; marks it changed. Throws when the entity is not alive or has none.</summary>
    /// <param name="entity">The entity.</param>
    public ref T this[Entity entity] => ref _world.Get<T>(entity);

    /// <inheritdoc cref="Lookup{T}.Has"/>
    public bool Has(Entity entity) => _world.IsAlive(entity) && _world.Has<T>(entity);

    /// <inheritdoc cref="Lookup{T}.TryGet"/>
    public bool TryGet(Entity entity, out T value) => _world.TryGet(entity, out value);
}

/// <content>Components of any entity, for systems.</content>
public sealed unsafe partial class World
{
    /// <summary>Read access to <typeparamref name="T"/> of any entity, as a system's parameter gets it.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public Lookup<T> Lookup<T>()
        where T : unmanaged => new(this);

    /// <summary>Write access to <typeparamref name="T"/> of any entity, as a system's parameter gets it.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public LookupMut<T> LookupMut<T>()
        where T : unmanaged => new(this);
}
