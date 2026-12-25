using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// Which bytes of a component are the game's state. Left out are the gaps between fields, which hold whatever was in memory, pointers and
/// <see cref="ResourceHandle{T}"/>s, which are numbers of this process, and what <see cref="NoStateHashAttribute"/> marks. A
/// <see cref="StringName"/> counts as its text.
/// </summary>
/// <param name="name">The component's type, by name: ids differ between runs.</param>
/// <param name="mask">One byte per byte of the component, 0xFF for state; null when all of it is.</param>
/// <param name="names">Where its <see cref="StringName"/>s are.</param>
/// <param name="isEmpty">Nothing of it is state.</param>
internal sealed class StateLayout(ulong name, byte[]? mask, int[] names, bool isEmpty)
{
    // By component id. Only the thread that hashes writes it.
    private static StateLayout?[] s_layouts = [];

    public readonly ulong Name = name;
    public readonly byte[]? Mask = mask;
    public readonly int[] Names = names;
    public readonly bool IsEmpty = isEmpty;

    public static StateLayout Of(int component)
    {
        var layouts = Volatile.Read(ref s_layouts);
        return component < layouts.Length && layouts[component] is { } known ? known : Add(component);
    }

    private static StateLayout Add(int component)
    {
        ref readonly var info = ref ComponentRegistry.Info(component);
        var bytes = new byte[Math.Max(info.Size, 1)];
        var names = new List<int>();
        if (info.Size > 0 && info.Type != typeof(void))
            Mark(info.Type, bytes, names);
        var isEmpty = names.Count == 0 && !bytes.AsSpan().ContainsAnyExcept((byte)0);
        var isWhole = names.Count == 0 && !bytes.AsSpan().ContainsAnyExcept(byte.MaxValue);
        var layout = new StateLayout(XxHash64.Hash(info.Type.ToString()), isWhole ? null : bytes, [.. names], isEmpty);

        var layouts = s_layouts;
        if (component >= layouts.Length)
            Array.Resize(ref layouts, Math.Max(component + 1, ComponentRegistry.Count));
        layouts[component] = layout;
        Volatile.Write(ref s_layouts, layouts);
        return layout;
    }

    /// <summary>Sets the bytes of <paramref name="mask"/>, which is one <paramref name="type"/>, that are state.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "A trimmed game may have lost the metadata of a field that nothing names. Its bytes are then not hashed, in the recording as in the replay.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "As above.")]
    private static void Mark(Type type, Span<byte> mask, List<int> names, int offset = 0)
    {
        if (type.IsPointer || type.IsFunctionPointer || type == typeof(nint) || type == typeof(nuint) || type.IsDefined(typeof(NoStateHashAttribute), inherit: false)
            || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ResourceHandle<>)))
            return;
        if (type == typeof(StringName))
        {
            names.Add(offset);
            return;
        }

        if (type.IsPrimitive || type.IsEnum || type == typeof(decimal) || type.IsDefined(typeof(UnsafeValueTypeAttribute), inherit: false)) // the last is a fixed buffer
        {
            mask.Fill(byte.MaxValue);
            return;
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            // Reflection boxes a nullable as its value. Its flag comes first, and the value ends where the nullable does.
            var value = RuntimeHelpers.SizeOf(underlying.TypeHandle);
            mask[0] = byte.MaxValue;
            Mark(underlying, mask[^value..], names, offset + mask.Length - value);
            return;
        }

        var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } array && fields is [var element])
        {
            var stride = mask.Length / array.Length;
            for (var i = 0; i < array.Length; i++)
                Mark(element.FieldType, mask.Slice(i * stride, stride), names, offset + (i * stride));
            return;
        }

        foreach (var field in fields)
        {
            if (field.IsDefined(typeof(NoStateHashAttribute), inherit: false))
                continue;
            var (start, size) = Place(type, field, mask.Length);
            if (start >= 0) // an empty struct has no bytes
                Mark(field.FieldType, mask.Slice(start, size), names, offset + start);
        }
    }

    // Reflection does not tell where a field is (Marshal.OffsetOf is about the marshalled form): set it to ones and look.
    internal static (int Start, int Size) Place(Type type, FieldInfo field, int size)
    {
        var length = RuntimeHelpers.SizeOf(field.FieldType.TypeHandle);
        var ones = new byte[length];
        ones.AsSpan().Fill(1); // also a valid bool
        var zero = new byte[size];
        var owner = RuntimeHelpers.Box(ref zero[0], type.TypeHandle)!;
        field.SetValue(owner, RuntimeHelpers.Box(ref ones[0], field.FieldType.TypeHandle));
        var start = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<StrongBox<byte>>(owner).Value, size).IndexOf((byte)1);
        return (start, length);
    }
}
