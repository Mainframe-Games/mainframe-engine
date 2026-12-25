using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>
/// Turns components of an old type into ones of its next version. Fields go by their name; one that is new has the value of a new component, and numbers are converted when the type
/// of a field changed. A component whose <see cref="SerializedVersionAttribute"/> went up goes through its migrations, as in a scene file.
/// </summary>
/// <param name="types">What takes the place of what.</param>
/// <param name="successor">The object that takes the place of a resource.</param>
/// <param name="notes">Gets what was lost.</param>
internal sealed class ComponentConversions(TypeSwap types, Func<object?, object?> successor, HashSet<string> notes) : IDisposable
{
    private static readonly MethodInfo s_handleOf = typeof(ComponentConversions).GetMethod(nameof(HandleOf), TypeSwap.Declared)!;

    private readonly Dictionary<Type, ComponentConversion> _conversions = [];
    private readonly List<Migration> _migrations = [];

    private readonly record struct Step(int From, int To, int Size, ComponentConversion? Convert, int ToSize);

    /// <summary>The conversion of an unmanaged struct for which there is a next version.</summary>
    public ComponentConversion Of(Type old)
    {
        if (!_conversions.TryGetValue(old, out var conversion))
            _conversions[old] = conversion = ByFields(old, types.Map(old)!, static _ => false, null);
        return conversion;
    }

    /// <summary>The swap for a component type, by its schemas when it has them.</summary>
    public ComponentSwap Swap(int id, ComponentSchema? before, ComponentSchema? now)
    {
        var old = ComponentRegistry.Info(id).Type;
        if (types.Map(old) is not { } next || !next.IsValueType || !IsUnmanaged(next))
        {
            notes.Add($"component {old.Name} is gone");
            return new ComponentSwap(-1, static (_, _) => { }, new Dictionary<int, int>());
        }

        var to = (int)typeof(ComponentType<>).MakeGenericType(next).GetField(nameof(ComponentType<int>.Id))!.GetValue(null)!;
        var offsets = new Dictionary<int, int>();
        if (typeof(ITag).IsAssignableFrom(old) || typeof(ITag).IsAssignableFrom(next))
        {
            var fresh = Fresh(next);
            return new ComponentSwap(to, (_, target) => fresh.AsSpan(0, target.Length).CopyTo(target), offsets);
        }

        foreach (var (name, offset) in Entities(old))
        {
            if (Entities(next).FirstOrDefault(entity => entity.Name == name) is { Name: not null } match)
                offsets[offset] = match.Offset;
        }

        if (before is null || now is null || now.Version <= before.Version)
            return new ComponentSwap(to, Of(old), offsets);
        var migration = new Migration(old, before, now, successor);
        _migrations.Add(migration);
        return new ComponentSwap(to, ByFields(old, next, now.HasField, migration.Convert), offsets);
    }

    public void Dispose()
    {
        foreach (var migration in _migrations)
            migration.Dispose();
    }

    /// <summary>A boxed struct as its next version.</summary>
    public object Convert(object boxed)
    {
        var next = types.Map(boxed.GetType())!;
        var result = RuntimeHelpers.GetUninitializedObject(next);
        Of(boxed.GetType())(Bytes(boxed), Bytes(result));
        return result;
    }

    /// <summary>An enum value as one of the next version: the one with the same name, else the same number.</summary>
    public static object ConvertEnum(object value, Type next)
    {
        var name = Enum.GetName(value.GetType(), value);
        if (name is not null && Enum.TryParse(next, name, out var same))
            return same;
        var result = RuntimeHelpers.GetUninitializedObject(next);
        ConvertNumber(Bytes(value), Enum.GetUnderlyingType(value.GetType()), Bytes(result), Enum.GetUnderlyingType(next));
        return result;
    }

    public static bool IsUnmanaged(Type type) =>
        type.IsPrimitive || type.IsEnum || type.IsPointer || type.IsFunctionPointer
        || (type.IsValueType && Array.TrueForAll(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), static field => IsUnmanaged(field.FieldType)));

    internal static Span<byte> Bytes(object boxed) => MemoryMarshal.CreateSpan(ref Unsafe.As<StrongBox<byte>>(boxed).Value, RuntimeHelpers.SizeOf(boxed.GetType().TypeHandle));

    // A new one, with the values that its fields start with.
    private static byte[] Fresh(Type type)
    {
        try
        {
            return Bytes(Activator.CreateInstance(type)!).ToArray();
        }
        catch (Exception e) when (e is TargetInvocationException or MissingMethodException)
        {
            return new byte[RuntimeHelpers.SizeOf(type.TypeHandle)];
        }
    }

    private ComponentConversion ByFields(Type old, Type next, Func<string, bool> isDone, ComponentConversion? start)
    {
        var steps = new List<Step>();
        if (types.Involves(old) || old != next)
            Add(old, 0, next, 0, steps, old.Name, isDone);
        else
            steps.Add(new Step(0, 0, RuntimeHelpers.SizeOf(old.TypeHandle), null, 0));
        var all = Joined(steps);
        var fresh = Fresh(next);
        return (from, to) =>
        {
            if (start is null)
                fresh.CopyTo(to);
            else
                start(from, to);
            foreach (var step in all)
            {
                if (step.Convert is null)
                    from.Slice(step.From, step.Size).CopyTo(to[step.To..]);
                else
                    step.Convert(from.Slice(step.From, step.Size), to.Slice(step.To, step.ToSize));
            }
        };
    }

    private static Step[] Joined(List<Step> steps)
    {
        var joined = new List<Step>();
        foreach (var step in steps.OrderBy(static step => step.From))
        {
            if (step.Convert is null && joined is [.., { Convert: null } last] && last.From + last.Size == step.From && last.To + last.Size == step.To)
                joined[^1] = last with { Size = last.Size + step.Size };
            else
                joined.Add(step);
        }

        return [.. joined];
    }

    private void Add(Type old, int from, Type next, int to, List<Step> steps, string path, Func<string, bool>? isDone = null)
    {
        var (size, nextSize) = (RuntimeHelpers.SizeOf(old.TypeHandle), RuntimeHelpers.SizeOf(next.TypeHandle));
        if (old == next && !types.Involves(old))
        {
            steps.Add(new Step(from, to, size, null, size));
        }
        else if (old.IsEnum && next.IsEnum && !IsSameEnum(old, next))
        {
            steps.Add(new Step(from, to, size, (source, target) => Bytes(ConvertEnum(RuntimeHelpers.Box(ref MemoryMarshal.GetReference(source), old.TypeHandle)!, next)).CopyTo(target), nextSize));
        }
        else if (Number(old) is { } number && Number(next) is { } nextNumber)
        {
            steps.Add(number == nextNumber ? new Step(from, to, size, null, size) : new Step(from, to, size, (source, target) => ConvertNumber(source, number, target, nextNumber), nextSize));
        }
        else if (Number(old) is not null || Number(next) is not null)
        {
            notes.Add($"{path} starts again: it was {old.Name} and is {next.Name}");
        }
        else if (IsHandle(old) && IsHandle(next))
        {
            var handleOf = s_handleOf.MakeGenericMethod(next.GetGenericArguments());
            steps.Add(new Step(from, to, size, (source, target) => Handle(old, source, target, handleOf), nextSize));
        }
        else if (Nullable.GetUnderlyingType(old) is { } value && Nullable.GetUnderlyingType(next) is { } nextValue)
        {
            steps.Add(new Step(from, to, 1, null, 1)); // whether there is one; the value ends where the nullable does
            Add(value, from + size - RuntimeHelpers.SizeOf(value.TypeHandle), nextValue, to + nextSize - RuntimeHelpers.SizeOf(nextValue.TypeHandle), steps, path);
        }
        else if (old.IsDefined(typeof(UnsafeValueTypeAttribute), inherit: false)) // a fixed buffer
        {
            steps.Add(new Step(from, to, Math.Min(size, nextSize), null, 0));
        }
        else if (old.GetCustomAttribute<InlineArrayAttribute>() is { } array && next.GetCustomAttribute<InlineArrayAttribute>() is { } nextArray)
        {
            var (element, nextElement) = (Fields(old)[0].FieldType, Fields(next)[0].FieldType);
            for (var i = 0; i < Math.Min(array.Length, nextArray.Length); i++)
                Add(element, from + (i * (size / array.Length)), nextElement, to + (i * (nextSize / nextArray.Length)), steps, path);
        }
        else
        {
            foreach (var field in Fields(old))
            {
                if (isDone?.Invoke(field.Name) == true || Array.Find(Fields(next), other => other.Name == field.Name) is not { } match)
                    continue;
                var (start, _) = StateLayout.Place(old, field, size);
                var (nextStart, _) = StateLayout.Place(next, match, nextSize);
                if (start >= 0 && nextStart >= 0) // an empty struct has no bytes
                    Add(field.FieldType, from + start, match.FieldType, to + nextStart, steps, $"{path}.{field.Name}");
            }
        }
    }

    private static FieldInfo[] Fields(Type type) => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    // The numbers of all names, so that most enums are copied as they are.
    private static bool IsSameEnum(Type old, Type next) =>
        Enum.GetUnderlyingType(old) == Enum.GetUnderlyingType(next)
        && Array.TrueForAll(old.GetFields(BindingFlags.Static | BindingFlags.Public), field => next.GetField(field.Name)?.GetRawConstantValue() is not { } value || value.Equals(field.GetRawConstantValue()));

    private static bool IsHandle(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ResourceHandle<>);

    private static Type? Number(Type type) => type.IsEnum ? Enum.GetUnderlyingType(type) : type.IsPrimitive ? type : null;

    private static void ConvertNumber(ReadOnlySpan<byte> from, Type old, Span<byte> to, Type next)
    {
        var value = RuntimeHelpers.Box(ref MemoryMarshal.GetReference(from), old.TypeHandle)!;
        try
        {
            Bytes(System.Convert.ChangeType(value, next, System.Globalization.CultureInfo.InvariantCulture)).CopyTo(to);
        }
        catch (Exception e) when (e is OverflowException or InvalidCastException)
        {
            // It keeps the value of a new one.
        }
    }

    private void Handle(Type old, ReadOnlySpan<byte> from, Span<byte> to, MethodInfo handleOf)
    {
        var handle = (IResourceHandle)RuntimeHelpers.Box(ref MemoryMarshal.GetReference(from), old.TypeHandle)!;
        if (successor(handle.Resource) is { } resource)
            Bytes(handleOf.Invoke(null, [resource])!).CopyTo(to);
        else
            to.Clear();
    }

    private static ResourceHandle<T> HandleOf<T>(object resource)
        where T : Resource => resource is T same ? ResourceHandle.Of(same) : default;

    // The entity fields that a component names (IEntityReferences), by their path.
    private static List<(string Name, int Offset)> Entities(Type type)
    {
        var id = (int)typeof(ComponentType<>).MakeGenericType(type).GetField(nameof(ComponentType<int>.Id))!.GetValue(null)!;
        var named = ComponentRegistry.Info(id).EntityOffsets;
        var found = new List<(string Name, int Offset)>();
        if (named.Length > 0)
            Collect(type, 0, "");
        return found;

        void Collect(Type owner, int start, string path)
        {
            if (owner.GetCustomAttribute<InlineArrayAttribute>() is { } array)
            {
                var element = Fields(owner)[0].FieldType;
                for (var i = 0; i < array.Length; i++)
                    Visit(element, start + (i * RuntimeHelpers.SizeOf(element.TypeHandle)), $"{path}[{i}]");
                return;
            }

            if (owner.IsPrimitive || owner.IsEnum || Nullable.GetUnderlyingType(owner) is not null)
                return;
            foreach (var field in Fields(owner))
            {
                var (offset, _) = StateLayout.Place(owner, field, RuntimeHelpers.SizeOf(owner.TypeHandle));
                if (offset >= 0)
                    Visit(field.FieldType, start + offset, $"{path}.{field.Name}");
            }
        }

        void Visit(Type fieldType, int offset, string path)
        {
            if (fieldType != typeof(Entity))
                Collect(fieldType, offset, path);
            else if (named.Contains(offset))
                found.Add((path, offset));
        }
    }

    /// <summary>Saves a component as a file would have it, and reads that with the new schema, whose migrations bring it along.</summary>
    private sealed class Migration(Type old, ComponentSchema before, ComponentSchema now, Func<object?, object?> successor) : IDisposable
    {
        private readonly World _world = new();

        public void Dispose() => _world.Dispose();

        public void Convert(ReadOnlySpan<byte> from, Span<byte> to)
        {
            var context = new Saved();
            var entity = _world.Spawn();
            before.Unbox(_world, entity, RuntimeHelpers.Box(ref MemoryMarshal.GetReference(from), old.TypeHandle));
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer))
                before.Write(writer, _world, entity, context);
            using var json = JsonDocument.Parse(buffer.WrittenMemory);
            now.Apply(_world, entity, json.RootElement, before.Version, new Loaded(context, successor), "code reload");
            Bytes(now.Box(_world, entity)).CopyTo(to);
            _world.Despawn(entity);
        }

        private sealed class Saved : SerializationContext
        {
            public readonly List<Resource> Resources = [];

            public override string AddResource(Resource resource)
            {
                Resources.Add(resource);
                return $"{Resources.Count - 1}";
            }

            public override string? IdOf(Entity entity) => entity.IsNull ? null : $"{entity.Index}:{entity.Generation}";
        }

        private sealed class Loaded(Saved saved, Func<object?, object?> successor) : DeserializationContext
        {
            public override Resource GetResource(string key) =>
                (Resource)successor(saved.Resources[int.Parse(key, System.Globalization.CultureInfo.InvariantCulture)])!;

            public override Entity FindEntity(string id)
            {
                var split = id.IndexOf(':', StringComparison.Ordinal);
                return new Entity(
                    int.Parse(id.AsSpan(0, split), System.Globalization.CultureInfo.InvariantCulture), uint.Parse(id.AsSpan(split + 1), System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }
}
