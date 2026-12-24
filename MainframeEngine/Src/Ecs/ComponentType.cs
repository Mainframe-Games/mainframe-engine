using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// Marks a component type as a tag: a flag with no data (<c>struct Static : ITag;</c>). A tag takes no room in a chunk
/// and has no column to read; queries filter on it. Adding or removing one moves the entity to another archetype, so
/// state that flips often belongs in a <see cref="bool"/> or bitmask field of a component instead.
/// </summary>
public interface ITag;

/// <summary>What the worlds know about a component type. Ids are per process, in order of first use.</summary>
internal readonly struct ComponentInfo(Type type, int size, int alignment, int[] entityOffsets)
{
    public readonly Type Type = type;

    /// <summary>Bytes per entity in a chunk; 0 for a tag.</summary>
    public readonly int Size = size;

    public readonly int Alignment = alignment;

    /// <summary>Where the <see cref="Entity"/> fields are that <see cref="IEntityReferences"/> names, in bytes.</summary>
    public readonly int[] EntityOffsets = entityOffsets;
}

/// <summary>The process-wide table of component types. Entries never change once published, except by <see cref="Forget"/>.</summary>
internal static class ComponentRegistry
{
    private static readonly Lock s_lock = new();
    private static ComponentInfo[] s_infos = new ComponentInfo[64];
    private static int s_count;

    public static int Count => Volatile.Read(ref s_count);

    public static int Register(Type type, int size, int alignment, int[] entityOffsets)
    {
        lock (s_lock)
        {
            var infos = s_infos;
            if (s_count == infos.Length)
            {
                Array.Resize(ref infos, infos.Length * 2);
                Volatile.Write(ref s_infos, infos);
            }

            infos[s_count] = new ComponentInfo(type, size, alignment, entityOffsets);
            Volatile.Write(ref s_count, s_count + 1);
            return s_count - 1;
        }
    }

    /// <summary>Lets go of the types of a game assembly that is being unloaded. Their ids stay taken; the same types from its next build get new ones.</summary>
    public static void Forget(System.Reflection.Assembly assembly)
    {
        lock (s_lock)
        {
            var infos = s_infos.ToArray();
            for (var id = 0; id < s_count; id++)
            {
                if (infos[id].Type.Assembly == assembly)
                    infos[id] = new ComponentInfo(typeof(void), infos[id].Size, infos[id].Alignment, infos[id].EntityOffsets);
            }

            Volatile.Write(ref s_infos, infos);
        }
    }

    public static ref readonly ComponentInfo Info(int id) => ref Volatile.Read(ref s_infos)[id];
}

/// <summary>
/// The id, size and kind of the component type <typeparamref name="T"/>. A component is an <c>unmanaged</c> struct:
/// plain data with no object references, so chunks are blittable. Asset references are handles, never objects.
/// </summary>
/// <typeparam name="T">The component type.</typeparam>
public static class ComponentType<T>
    where T : unmanaged
{
    /// <summary>True when <typeparamref name="T"/> is an <see cref="ITag"/>.</summary>
    public static readonly bool IsTag = typeof(ITag).IsAssignableFrom(typeof(T));

    /// <summary>Bytes one entity's value takes in a chunk; 0 for a tag.</summary>
    public static readonly int Size = IsTag ? 0 : Unsafe.SizeOf<T>();

    /// <summary>The type's id in this process, assigned at first use. Not stable between runs: never store it.</summary>
    public static readonly int Id = ComponentRegistry.Register(
        typeof(T),
        Size,
        IsTag ? 1 : Unsafe.SizeOf<AlignmentProbe>() - Unsafe.SizeOf<T>(),
        EntityVisitor.OffsetsIn<T>());

#pragma warning disable CS0649, CS0169 // The fields only shape the struct: its size minus T's is T's alignment.
    private struct AlignmentProbe
    {
        public byte Offset;
        public T Value;
    }
#pragma warning restore CS0649, CS0169
}
