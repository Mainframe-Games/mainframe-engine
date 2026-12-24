using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// A buffer of structural changes (spawn, despawn, add, remove) to make later (docs/engine/ecs.md#commands). Systems
/// record into one while queries are being iterated, which is when the world refuses the changes themselves, and the
/// buffer is applied at a sync point, in the order recorded. One thread records into a buffer at a time: parallel
/// work takes one buffer per thread (<see cref="World.GetCommands"/>). Recording allocates nothing once the buffer has
/// grown to its working size.
/// </summary>
/// <example><code>
/// var commands = world.GetCommands();
/// foreach (var chunk in world.Query&lt;Health&gt;())
/// {
///     var healths = chunk.ReadColumn&lt;Health&gt;();
///     for (var i = 0; i &lt; chunk.Count; i++)
///     {
///         if (healths[i].Value &lt;= 0)
///             commands.Despawn(chunk.Entities[i]);
///     }
/// }
///
/// world.ApplyCommands();
/// </code></example>
public sealed unsafe class Commands
{
    private const int OpSpawn = 1;
    private const int OpDespawn = 2;
    private const int OpAdd = 3;
    private const int OpRemove = 4;
    private const int OpSpawnPrefab = 5;
    private const int OpSpawnPrefab2D = 6;

    private readonly World _world;
    private byte[] _data = new byte[1024];
    private readonly List<Prefab> _prefabs = [];
    private int _length;
    private int _count;

    internal Commands(World world) => _world = world;

    /// <summary>Commands recorded and not yet applied.</summary>
    public int Count => _count;

    /// <summary>True when nothing is waiting.</summary>
    public bool IsEmpty => _count == 0;

    /// <summary>
    /// Records the creation of an entity with no components and returns its handle now, so later commands and
    /// components can name it. The entity is not alive until the buffer is applied.
    /// </summary>
    public Entity Spawn()
    {
        var entity = _world.Reserve();
        WriteHeader(OpSpawn, entity, 0);
        return entity;
    }

    /// <summary>Records the creation of an entity with one component; see <see cref="Spawn()"/>.</summary>
    /// <typeparam name="T1">The component or tag type.</typeparam>
    public Entity Spawn<T1>(in T1 c1)
        where T1 : unmanaged
    {
        var entity = _world.Reserve();
        WriteHeader(OpSpawn, entity, 1);
        WriteComponent(c1);
        return entity;
    }

    /// <summary>Records the creation of an entity with two components of different types; see <see cref="Spawn()"/>.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    public Entity Spawn<T1, T2>(in T1 c1, in T2 c2)
        where T1 : unmanaged
        where T2 : unmanaged
    {
        World.ThrowIfRepeated([ComponentType<T1>.Id, ComponentType<T2>.Id]);
        var entity = _world.Reserve();
        WriteHeader(OpSpawn, entity, 2);
        WriteComponent(c1);
        WriteComponent(c2);
        return entity;
    }

    /// <summary>Records the creation of an entity with three components of different types; see <see cref="Spawn()"/>.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    public Entity Spawn<T1, T2, T3>(in T1 c1, in T2 c2, in T3 c3)
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
    {
        World.ThrowIfRepeated([ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id]);
        var entity = _world.Reserve();
        WriteHeader(OpSpawn, entity, 3);
        WriteComponent(c1);
        WriteComponent(c2);
        WriteComponent(c3);
        return entity;
    }

    /// <summary>Records the creation of an entity with four components of different types; see <see cref="Spawn()"/>.</summary>
    /// <typeparam name="T1">A component or tag type.</typeparam>
    /// <typeparam name="T2">Another one.</typeparam>
    /// <typeparam name="T3">Another one.</typeparam>
    /// <typeparam name="T4">Another one.</typeparam>
    public Entity Spawn<T1, T2, T3, T4>(in T1 c1, in T2 c2, in T3 c3, in T4 c4)
        where T1 : unmanaged
        where T2 : unmanaged
        where T3 : unmanaged
        where T4 : unmanaged
    {
        World.ThrowIfRepeated([ComponentType<T1>.Id, ComponentType<T2>.Id, ComponentType<T3>.Id, ComponentType<T4>.Id]);
        var entity = _world.Reserve();
        WriteHeader(OpSpawn, entity, 4);
        WriteComponent(c1);
        WriteComponent(c2);
        WriteComponent(c3);
        WriteComponent(c4);
        return entity;
    }

    /// <summary>
    /// Records <see cref="World.Spawn(Prefab, in LocalTransform)"/> and returns the root's handle now; see <see cref="Spawn()"/>.
    /// Use the world's bulk <see cref="World.Spawn(Prefab, ReadOnlySpan{LocalTransform}, Span{Entity})"/> for many copies.
    /// </summary>
    public Entity Spawn(Prefab prefab, in LocalTransform place) => SpawnAt(OpSpawnPrefab, prefab, place);

    /// <summary>As <see cref="Spawn(Prefab, in LocalTransform)"/>, for a prefab on the canvas.</summary>
    public Entity Spawn(Prefab prefab, in LocalTransform2D place) => SpawnAt(OpSpawnPrefab2D, prefab, place);

    private Entity SpawnAt<T>(int op, Prefab prefab, in T place)
        where T : unmanaged
    {
        World.ThrowIfNotPlaceable<T>(prefab);
        var root = _world.Reserve();
        var number = _prefabs.IndexOf(prefab);
        if (number < 0)
        {
            number = _prefabs.Count;
            _prefabs.Add(prefab);
        }

        WriteHeader(op, root, number);
        Unsafe.WriteUnaligned(ref Reserve(sizeof(T)), place);
        return root;
    }

    /// <summary>Records a despawn. Applying it to an entity that is no longer alive does nothing.</summary>
    public void Despawn(Entity entity) => WriteHeader(OpDespawn, entity, 0);

    /// <summary>
    /// Records <see cref="World.Add{T}"/>: the entity gets the component, or its value is overwritten. Applying it to
    /// an entity that is no longer alive does nothing.
    /// </summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public void Add<T>(Entity entity, in T value = default)
        where T : unmanaged
    {
        WriteHeader(OpAdd, entity, 1);
        WriteComponent(value);
    }

    /// <summary>
    /// Records <see cref="World.Remove{T}"/>. Applying it to an entity that is no longer alive, or has no
    /// <typeparamref name="T"/>, does nothing.
    /// </summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public void Remove<T>(Entity entity)
        where T : unmanaged => WriteHeader(OpRemove, entity, ComponentType<T>.Id);

    /// <summary>
    /// Makes the recorded changes, in order, and empties the buffer. Not while a query is being iterated.
    /// </summary>
    public void Apply()
    {
        _world.ThrowIfDisposed();
        _world.ThrowIfIterating();
        _world.CountCommands(_count);
        try
        {
            fixed (byte* data = _data)
            {
                var at = data;
                var end = data + _length;
                while (at < end)
                {
                    var header = Unsafe.ReadUnaligned<Header>(at);
                    at += sizeof(Header);
                    switch (header.Op)
                    {
                        case OpSpawn:
                            at = _world.ApplySpawn(header.Entity, at, header.Argument);
                            break;
                        case OpSpawnPrefab:
                            _world.ApplySpawn(_prefabs[header.Argument], header.Entity, Unsafe.ReadUnaligned<LocalTransform>(at));
                            at += sizeof(LocalTransform);
                            break;
                        case OpSpawnPrefab2D:
                            _world.ApplySpawn(_prefabs[header.Argument], header.Entity, Unsafe.ReadUnaligned<LocalTransform2D>(at));
                            at += sizeof(LocalTransform2D);
                            break;
                        case OpDespawn:
                            if (_world.IsAlive(header.Entity))
                                _world.Despawn(header.Entity);
                            break;
                        case OpAdd:
                            at = _world.ApplyAdd(header.Entity, at);
                            break;
                        default:
                            _world.ApplyRemove(header.Entity, header.Argument);
                            break;
                    }
                }
            }
        }
        finally
        {
            // A command that throws must not be applied again with the ones before it.
            _prefabs.Clear();
            _length = 0;
            _count = 0;
        }
    }

    /// <summary>Drops the recorded changes without making them; the entities their spawns reserved are released.</summary>
    public void Clear()
    {
        fixed (byte* data = _data)
        {
            var at = data;
            var end = data + _length;
            while (at < end)
            {
                var header = Unsafe.ReadUnaligned<Header>(at);
                at += sizeof(Header);
                if (header.Op is OpSpawn or OpSpawnPrefab or OpSpawnPrefab2D)
                    _world.Release(header.Entity);
                if (header.Op == OpSpawnPrefab)
                    at += sizeof(LocalTransform);
                else if (header.Op == OpSpawnPrefab2D)
                    at += sizeof(LocalTransform2D);
                var components = header.Op == OpSpawn ? header.Argument : header.Op == OpAdd ? 1 : 0;
                for (var i = 0; i < components; i++)
                    at += sizeof(ComponentHeader) + Unsafe.ReadUnaligned<ComponentHeader>(at).Size;
            }
        }

        _prefabs.Clear();
        _length = 0;
        _count = 0;
    }

    private void WriteHeader(int op, Entity entity, int argument)
    {
        _world.ThrowIfDisposed();
        var header = new Header { Op = op, Argument = argument, Entity = entity };
        Unsafe.WriteUnaligned(ref Reserve(sizeof(Header)), header);
        _count++;
    }

    private void WriteComponent<T>(in T value)
        where T : unmanaged
    {
        var size = ComponentType<T>.Size;
        ref var target = ref Reserve(sizeof(ComponentHeader) + size);
        Unsafe.WriteUnaligned(ref target, new ComponentHeader { Id = ComponentType<T>.Id, Size = size });
        if (size > 0)
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, sizeof(ComponentHeader)), value);
    }

    private ref byte Reserve(int bytes)
    {
        if (_length + bytes > _data.Length)
            Array.Resize(ref _data, Math.Max(_data.Length * 2, _length + bytes));
        ref var start = ref _data[_length];
        _length += bytes;
        return ref start;
    }

    /// <summary>Starts every command. <see cref="Argument"/>: a spawn's component count, or a remove's component id.</summary>
    private struct Header
    {
        public int Op;
        public int Argument;
        public Entity Entity;
    }

    /// <summary>Precedes each component value of a spawn or an add.</summary>
    internal struct ComponentHeader
    {
        public int Id;
        public int Size;
    }
}
