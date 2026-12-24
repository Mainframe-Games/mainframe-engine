using System.Reflection;

namespace MainframeEngine.Networking;

/// <summary>
/// The component types with <see cref="ReplicatedAttribute"/>, which networked entities are replicated with. Generated module initializers register them when their
/// assembly loads.
/// </summary>
public static class ReplicationRegistry
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<Type, ReplicatedComponent> ComponentsByType = EngineReplication.Components.ToDictionary(static component => component.Type);

    /// <summary>Registers a component type of networked entities (a reloaded assembly's replaces the old one).</summary>
    public static void Register(ReplicatedComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        lock (Gate)
            ComponentsByType[component.Type] = component;
    }

    /// <summary>The component types that networked entities are replicated with, in the order both ends number them.</summary>
    public static IReadOnlyList<ReplicatedComponent> Components
    {
        get
        {
            Serialization.TypeRegistry.InitializeLoadedAssemblies();
            lock (Gate)
                return [.. ComponentsByType.Values.OrderBy(static component => component.Name, StringComparer.Ordinal)];
        }
    }

    /// <summary>Removes every type declared in <paramref name="assembly"/> (editor code reload).</summary>
    public static void UnregisterAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        lock (Gate)
        {
            foreach (var type in ComponentsByType.Keys.Where(t => t.Assembly == assembly).ToArray())
                ComponentsByType.Remove(type);
        }
    }
}

/// <summary>FNV-1a helpers for protocol fingerprints.</summary>
internal static class Fnv
{
    public const uint Offset = 2166136261;
    private const uint Prime = 16777619;

    public static uint Add(uint hash, string text)
    {
        foreach (var c in text)
            hash = (hash ^ c) * Prime;
        return (hash ^ 0xFF) * Prime; // separator
    }

    public static uint Add(uint hash, uint value)
    {
        for (var i = 0; i < 4; i++)
        {
            hash = (hash ^ (value & 0xFF)) * Prime;
            value >>= 8;
        }

        return hash;
    }
}
