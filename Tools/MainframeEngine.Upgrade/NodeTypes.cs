using System.Reflection;
using MainframeEngine.Serialization;

namespace MainframeEngine.Upgrade;

/// <summary>The node types that this library knows, by the names that scenes have, with what the readers of scene files need of them. The engine's own registry has none of these.</summary>
internal static class NodeTypes
{
    private static readonly Lock s_lock = new();
    private static readonly Dictionary<Type, NodeTypeInfo> s_infos = [];
    private static readonly Dictionary<string, Type> s_types = typeof(NodeTypes).Assembly.GetTypes()
        .Where(static type => type.IsAssignableTo(typeof(Node)) && !type.IsAbstract && type != typeof(MissingNode))
        .ToDictionary(static type => type.Name, StringComparer.Ordinal);

    /// <summary>The type that scenes call <paramref name="name"/>; null for one of a game.</summary>
    public static NodeTypeInfo? Get(string name)
    {
        lock (s_lock)
            return s_types.TryGetValue(name, out var type) ? Get(type) : null;
    }

    /// <summary>Has scenes find a type of a game by its name.</summary>
    public static void Add(Type type)
    {
        lock (s_lock)
            s_types[type.Name] = type;
    }

    /// <summary>The type of <paramref name="node"/>.</summary>
    public static NodeTypeInfo Of(Node node) => Get(node.GetType());

    /// <summary>A type, with all the properties it has, those of the types it derives from first.</summary>
    public static NodeTypeInfo Get(Type type)
    {
        lock (s_lock)
        {
            if (s_infos.TryGetValue(type, out var known))
                return known;
            var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(static property => property.IsDefined(typeof(ExportAttribute)))
                .OrderBy(static property => DepthOf(property.DeclaringType!))
                .Select(property => Call<ExportPropertyInfo>(nameof(PropertyOf), [type, property.PropertyType], property))
                .ToArray();
            var migrations = type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(static method => method.IsDefined(typeof(SerializedMigrationAttribute)))
                .Select(static method => new MigrationInfo(method.GetCustomAttribute<SerializedMigrationAttribute>()!.FromVersion, method.CreateDelegate<Action<PropertyBag>>()))
                .ToArray();
            return s_infos[type] = new NodeTypeInfo(
                type.Name, type, null, type.IsAbstract ? null : () => Activator.CreateInstance(type)!, properties, [], migrations, migrations.Length + 1, NodeTypeTraits.Node);
        }
    }

    private static int DepthOf(Type type) => type.BaseType is { } above ? DepthOf(above) + 1 : 0;

    private static T Call<T>(string method, Type[] types, params object[] arguments) =>
        (T)typeof(NodeTypes).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(types).Invoke(null, arguments)!;

    private static ExportPropertyInfo<TOwner, TValue> PropertyOf<TOwner, TValue>(PropertyInfo property)
        where TOwner : class =>
        new(property.Name, property.GetMethod!.CreateDelegate<Func<TOwner, TValue>>(), property.SetMethod!.CreateDelegate<Action<TOwner, TValue>>(), CodecOf<TValue>());

    private static ValueCodec<T> CodecOf<T>()
    {
        var type = typeof(T);
        if (type.IsEnum)
            return Call<ValueCodec<T>>(nameof(EnumOf), [type]);
        if (type.IsAssignableTo(typeof(Resource)))
            return Call<ValueCodec<T>>(nameof(ResourceOf), [type]);
        if (type.IsArray)
            return Call<ValueCodec<T>>(nameof(ArrayOf), [type.GetElementType()!]);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            return Call<ValueCodec<T>>(nameof(ListOf), type.GetGenericArguments());
        if (Nullable.GetUnderlyingType(type) is { } value)
            return Call<ValueCodec<T>>(nameof(NullableOf), [value]);
        return Codecs.Get<T>();
    }

    private static ValueCodec<T> EnumOf<T>()
        where T : struct, Enum => Codecs.EnumOf<T>();

    private static ValueCodec<T?> ResourceOf<T>()
        where T : Resource => Codecs.ResourceOf<T>();

    private static ValueCodec<T[]> ArrayOf<T>() => Codecs.ArrayOf(CodecOf<T>());

    private static ValueCodec<List<T>> ListOf<T>() => Codecs.ListOf(CodecOf<T>());

    private static ValueCodec<T?> NullableOf<T>()
        where T : struct => Codecs.NullableOf(CodecOf<T>());
}
