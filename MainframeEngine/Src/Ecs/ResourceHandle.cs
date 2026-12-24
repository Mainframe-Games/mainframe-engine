using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// A <see cref="Resource"/> in a component: components hold no object references, so they hold the number the resource has in a
/// table. Get one with <see cref="ResourceHandle.Of{T}"/>. It is the same in every world, so prefabs can carry it, but not
/// from one run to the next. <c>default</c> is no resource.
/// </summary>
/// <typeparam name="T">The type of the resource.</typeparam>
public readonly struct ResourceHandle<T> : IEquatable<ResourceHandle<T>>, IResourceHandle
    where T : Resource
{
    private readonly int _index; // from 1
    private readonly int _generation;

    internal ResourceHandle(int index, int generation)
    {
        _index = index;
        _generation = generation;
    }

    /// <summary>The resource; null for <c>default</c> and after <see cref="ResourceHandle.Release{T}"/>. Any thread may ask.</summary>
    public T? Value => ResourceTable<T>.Find(_index, _generation);

    Resource? IResourceHandle.Resource => Value;

    /// <inheritdoc/>
    public bool Equals(ResourceHandle<T> other) => _index == other._index && _generation == other._generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ResourceHandle<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_index, _generation);

    /// <summary>The file or name of the resource, or its type; <c>none</c> without one.</summary>
    public override string ToString() => Value switch
    {
        null => "none",
        { ResourcePath: { Length: > 0 } path } => path,
        { ResourceName: { Length: > 0 } name } => name,
        var resource => resource.GetType().Name,
    };

    /// <summary>The same resource.</summary>
    public static bool operator ==(ResourceHandle<T> left, ResourceHandle<T> right) => left.Equals(right);

    /// <summary>Another resource.</summary>
    public static bool operator !=(ResourceHandle<T> left, ResourceHandle<T> right) => !left.Equals(right);
}

/// <summary>A <see cref="ResourceHandle{T}"/> for a tool that knows its type only at run time.</summary>
internal interface IResourceHandle
{
    Resource? Resource { get; }
}

/// <summary>Gives resources their <see cref="ResourceHandle{T}"/>s.</summary>
public static class ResourceHandle
{
    /// <summary>
    /// The handle of <paramref name="resource"/>, the same one every time. From the first call on the resource stays in memory
    /// until <see cref="Release{T}"/>.
    /// </summary>
    /// <typeparam name="T">The type of the resource.</typeparam>
    /// <param name="resource">The resource.</param>
    public static ResourceHandle<T> Of<T>(T resource)
        where T : Resource
    {
        ArgumentNullException.ThrowIfNull(resource);
        return ResourceTable<T>.Add(resource);
    }

    /// <summary>Lets go of <paramref name="resource"/>: the handles to it that are left have no <see cref="ResourceHandle{T}.Value"/>.</summary>
    /// <typeparam name="T">The type its handles were made with.</typeparam>
    /// <param name="resource">The resource.</param>
    /// <returns>False when it had no handle.</returns>
    public static bool Release<T>(T resource)
        where T : Resource
    {
        ArgumentNullException.ThrowIfNull(resource);
        return ResourceTable<T>.Remove(resource);
    }
}

/// <summary>The tables of all types, for a tool that has to find every resource that components refer to (code reload).</summary>
internal static class ResourceTables
{
    private static readonly ConditionalWeakTable<Type, Func<object>[]> s_parts = []; // weak, or code of a game that was unloaded would stay

    /// <summary>Lists a table when it is first used.</summary>
    /// <returns>The lock for it.</returns>
    public static Lock Add(Type type, params Func<object>[] parts)
    {
        s_parts.Add(type, parts);
        return new Lock();
    }

    /// <summary>What the tables are made of.</summary>
    public static object[] All => [.. s_parts.SelectMany(static table => table.Value).Select(static part => part())];
}

/// <summary>The resources of one type that components refer to. Adding and removing lock; finding does not.</summary>
internal static class ResourceTable<T>
    where T : Resource
{
    private sealed class Entry(T value, int generation)
    {
        public readonly T Value = value;
        public readonly int Generation = generation;
    }

    private static readonly Action<Resource> s_remove = static resource => Remove((T)resource);
    private static readonly Lock s_lock = ResourceTables.Add(typeof(T), static () => s_entries!, static () => s_indices!);
    private static readonly Dictionary<T, int> s_indices = new(ReferenceEqualityComparer.Instance);
    private static readonly Stack<int> s_free = new();
    private static Entry?[] s_entries = new Entry?[16]; // replaced when it grows; an entry is written whole, by one reference
    private static int s_count = 1;
    private static int s_generation;

    public static T? Find(int index, int generation)
    {
        var entries = Volatile.Read(ref s_entries);
        return (uint)index < (uint)entries.Length && Volatile.Read(ref entries[index]) is { } entry && entry.Generation == generation
            ? entry.Value
            : null;
    }

    public static ResourceHandle<T> Add(T value)
    {
        lock (s_lock)
        {
            if (s_indices.TryGetValue(value, out var known))
                return new ResourceHandle<T>(known, s_entries[known]!.Generation);
            if (!s_free.TryPop(out var index))
                index = s_count++;
            if (index == s_entries.Length)
            {
                var grown = new Entry?[index * 2];
                s_entries.CopyTo(grown, 0);
                Volatile.Write(ref s_entries, grown);
            }

            Volatile.Write(ref s_entries[index], new Entry(value, ++s_generation));
            s_indices.Add(value, index);
            value.AddHandle(s_remove);
            return new ResourceHandle<T>(index, s_generation);
        }
    }

    /// <summary>How many have a handle.</summary>
    public static int Count
    {
        get
        {
            lock (s_lock)
                return s_indices.Count;
        }
    }

    public static bool Remove(T value)
    {
        lock (s_lock)
        {
            if (!s_indices.Remove(value, out var index))
                return false;
            Volatile.Write(ref s_entries[index], null);
            s_free.Push(index);
            return true;
        }
    }
}
