using System.Globalization;
using System.Numerics;
using System.Text.Json;
using MainframeEngine.Ecs;
using DrawingColor = System.Drawing.Color;

namespace MainframeEngine.Serialization;

/// <summary>Resolves resource references while writing a scene or resource file.</summary>
public abstract class SerializationContext
{
    /// <summary>Registers <paramref name="resource"/> in the file's resource table and returns its key.</summary>
    public abstract string AddResource(Resource resource);

    /// <summary>What the file calls <paramref name="entity"/>; null when it is not in the file.</summary>
    public virtual string? IdOf(Entity entity) => throw new NotSupportedException("Only the components of a scene can refer to entities.");
}

/// <summary>Resolves resource references while reading a scene or resource file.</summary>
public abstract class DeserializationContext
{
    /// <summary>The resource stored under <paramref name="key"/> in the file's resource table.</summary>
    public abstract Resource GetResource(string key);

    /// <summary>The entity that the file calls <paramref name="id"/>.</summary>
    public virtual Entity FindEntity(string id) => throw new NotSupportedException("Only the components of a scene can refer to entities.");

    /// <summary>
    /// A new inline resource from a value written as <c>{"type": …, "props": {…}}</c> (only migrations produce these:
    /// <see cref="PropertyBag.SetInlineResource"/>); its references resolve against this file's table.
    /// </summary>
    public virtual Resource CreateInlineResource(string typeName, JsonElement props, int version) =>
        throw new NotSupportedException($"An inline {typeName} cannot be read here.");

    /// <summary>A handle keeps its resource, also after the scene that named it is unloaded.</summary>
    internal virtual void Keep(Resource resource) => ResourceLoader.AddReference(resource);
}

/// <summary>
/// Reads and writes one value type as JSON. Vectors, quaternions and colors are arrays, enums are names,
/// resources are <c>{"res": "key"}</c> references into the file's resource table.
/// </summary>
public abstract class ValueCodec<T>
{
    public abstract void Write(Utf8JsonWriter writer, T value, SerializationContext context);

    public abstract T Read(JsonElement element, DeserializationContext context);

    /// <summary>Equality used to skip default values when saving and to diff scene instances.</summary>
    public virtual bool ValueEquals(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);

    /// <summary>
    /// A copy of a collection value (lists and arrays: a new collection whose elements are <paramref name="element"/>
    /// of each, so <see cref="Resource.Duplicate"/> can copy inline resources inside them); other values are returned
    /// as they are.
    /// </summary>
    public virtual T Copy(T value, Func<object?, object?> element) => value;
}

/// <summary>Built-in codecs. Generated registration code calls these; game code rarely needs to.</summary>
public static class Codecs
{
    static Codecs()
    {
        Cache<bool>.Value = new BooleanCodec();
        Cache<byte>.Value = new IntegerCodec<byte>();
        Cache<sbyte>.Value = new IntegerCodec<sbyte>();
        Cache<short>.Value = new IntegerCodec<short>();
        Cache<ushort>.Value = new IntegerCodec<ushort>();
        Cache<int>.Value = new IntegerCodec<int>();
        Cache<uint>.Value = new IntegerCodec<uint>();
        Cache<long>.Value = new IntegerCodec<long>();
        Cache<ulong>.Value = new IntegerCodec<ulong>();
        Cache<float>.Value = new FloatCodec();
        Cache<double>.Value = new DoubleCodec();
        Cache<string>.Value = new StringCodec();
        Cache<Vector2>.Value = new FloatArrayCodec<Vector2>(2, static (v, d) => { d[0] = v.X; d[1] = v.Y; }, static s => new Vector2(s[0], s[1]));
        Cache<Vector3>.Value = new FloatArrayCodec<Vector3>(3, static (v, d) => { d[0] = v.X; d[1] = v.Y; d[2] = v.Z; }, static s => new Vector3(s[0], s[1], s[2]));
        Cache<Vector2D>.Value = new DoubleArrayCodec<Vector2D>(2, static (v, i) => v[i], static s => new Vector2D(s[0], s[1]));
        Cache<Vector3D>.Value = new DoubleArrayCodec<Vector3D>(3, static (v, i) => v[i], static s => new Vector3D(s[0], s[1], s[2]));
        Cache<Vector4>.Value = new FloatArrayCodec<Vector4>(4, static (v, d) => { d[0] = v.X; d[1] = v.Y; d[2] = v.Z; d[3] = v.W; }, static s => new Vector4(s[0], s[1], s[2], s[3]));
        Cache<Quaternion>.Value = new FloatArrayCodec<Quaternion>(4, static (v, d) => { d[0] = v.X; d[1] = v.Y; d[2] = v.Z; d[3] = v.W; }, static s => new Quaternion(s[0], s[1], s[2], s[3]));
        Cache<DrawingColor>.Value = new FloatArrayCodec<DrawingColor>(4,
            static (c, d) => { d[0] = c.R / 255f; d[1] = c.G / 255f; d[2] = c.B / 255f; d[3] = c.A / 255f; },
            static s => DrawingColor.FromArgb(ToByte(s[3]), ToByte(s[0]), ToByte(s[1]), ToByte(s[2])),
            // Color.Equals also compares the "known color" name: Color.White != FromArgb(255, 255, 255, 255).
            static (a, b) => a.ToArgb() == b.ToArgb());
        Cache<Transform3D>.Value = new FloatArrayCodec<Transform3D>(12,
            static (t, d) =>
            {
                d[0] = t.Basis.X.X; d[1] = t.Basis.X.Y; d[2] = t.Basis.X.Z;
                d[3] = t.Basis.Y.X; d[4] = t.Basis.Y.Y; d[5] = t.Basis.Y.Z;
                d[6] = t.Basis.Z.X; d[7] = t.Basis.Z.Y; d[8] = t.Basis.Z.Z;
                d[9] = t.Origin.X; d[10] = t.Origin.Y; d[11] = t.Origin.Z;
            },
            static s => new Transform3D(
                new Basis(new Vector3(s[0], s[1], s[2]), new Vector3(s[3], s[4], s[5]), new Vector3(s[6], s[7], s[8])),
                new Vector3(s[9], s[10], s[11])));
        Cache<Transform2D>.Value = new FloatArrayCodec<Transform2D>(6,
            static (t, d) => { d[0] = t.X.X; d[1] = t.X.Y; d[2] = t.Y.X; d[3] = t.Y.Y; d[4] = t.Origin.X; d[5] = t.Origin.Y; },
            static s => new Transform2D(new Vector2(s[0], s[1]), new Vector2(s[2], s[3]), new Vector2(s[4], s[5])));
        Cache<Rect2>.Value = new FloatArrayCodec<Rect2>(4,
            static (r, d) => { d[0] = r.Position.X; d[1] = r.Position.Y; d[2] = r.Size.X; d[3] = r.Size.Y; },
            static s => new Rect2(s[0], s[1], s[2], s[3]));
        Cache<Vector2I>.Value = new FloatArrayCodec<Vector2I>(2, static (v, d) => { d[0] = v.X; d[1] = v.Y; }, static s => new Vector2I((int)s[0], (int)s[1]));
        Cache<Rect2I>.Value = new FloatArrayCodec<Rect2I>(4,
            static (r, d) => { d[0] = r.Position.X; d[1] = r.Position.Y; d[2] = r.Size.X; d[3] = r.Size.Y; },
            static s => new Rect2I((int)s[0], (int)s[1], (int)s[2], (int)s[3]));
        // ADR 0206: min then max corner (GpuParticles3D.VisibilityAabb).
        Cache<Aabb>.Value = new FloatArrayCodec<Aabb>(6,
            static (b, d) => { d[0] = b.Min.X; d[1] = b.Min.Y; d[2] = b.Min.Z; d[3] = b.Max.X; d[4] = b.Max.Y; d[5] = b.Max.Z; },
            static s => new Aabb(new Vector3(s[0], s[1], s[2]), new Vector3(s[3], s[4], s[5])));
        Cache<Color>.Value = new FloatArrayCodec<Color>(4, static (c, d) => { d[0] = c.R; d[1] = c.G; d[2] = c.B; d[3] = c.A; },
            static s => new Color(s[0], s[1], s[2], s[3]));
        Cache<NodePath>.Value = new NodePathCodec();
        Cache<Entity>.Value = new EntityCodec();
        Cache<AudioBusName>.Value = new AudioBusNameCodec();
        Cache<StringName>.Value = new StringNameCodec();
        Cache<ShaderParameter>.Value = new ShaderParameter.Codec(); // ShaderMaterial values (ADR 0205)
        // ADR 0223: [texture, x, y, w, h, duration], one line per frame.
        Cache<SpriteFrame>.Value = new FloatArrayCodec<SpriteFrame>(6,
            static (f, d) => { d[0] = f.Texture; d[1] = f.Region.Position.X; d[2] = f.Region.Position.Y; d[3] = f.Region.Size.X; d[4] = f.Region.Size.Y; d[5] = f.Duration; },
            static s => new SpriteFrame((int)s[0], new Rect2(s[1], s[2], s[3], s[4]), s[5]));
    }

    /// <summary>The built-in codec for <typeparamref name="T"/> (primitives, string, vectors, colors, transforms, NodePath).</summary>
    public static ValueCodec<T> Get<T>() =>
        Cache<T>.Value ?? throw new NotSupportedException($"No serialization codec for {typeof(T).FullName}.");

    /// <summary>Registers (or replaces) the codec for <typeparamref name="T"/>.</summary>
    public static void Register<T>(ValueCodec<T> codec) => Cache<T>.Value = codec ?? throw new ArgumentNullException(nameof(codec));

    /// <summary>
    /// A codec that looks up <typeparamref name="T"/>'s registered codec when used, not when created: generated type
    /// registration (which may run before the game registers its codecs) uses it for <see cref="SerializableValueAttribute"/>
    /// types.
    /// </summary>
    public static ValueCodec<T> Deferred<T>() => DeferredCodec<T>.Instance;

    private sealed class DeferredCodec<T> : ValueCodec<T>
    {
        public static readonly DeferredCodec<T> Instance = new();

        private static ValueCodec<T> Target => Cache<T>.Value is { } codec && codec is not DeferredCodec<T>
            ? codec
            : throw new InvalidOperationException($"No codec is registered for {typeof(T).FullName} ([SerializableValue]): call Codecs.Register before loading scenes or resources.");

        public override void Write(Utf8JsonWriter writer, T value, SerializationContext context) => Target.Write(writer, value, context);

        public override T Read(JsonElement element, DeserializationContext context) => Target.Read(element, context);

        public override bool ValueEquals(T a, T b) => Target.ValueEquals(a, b);

        public override T Copy(T value, Func<object?, object?> element) => Target.Copy(value, element);
    }

    /// <summary>
    /// A codec storing <typeparamref name="T"/> as a JSON array of <paramref name="count"/> numbers, like the built-in
    /// vectors and colours (for <see cref="SerializableValueAttribute"/> types).
    /// </summary>
    public static ValueCodec<T> FloatArray<T>(int count, Action<T, Span<float>> unpack, Func<float[], T> pack, Func<T, T, bool>? equals = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentNullException.ThrowIfNull(unpack);
        ArgumentNullException.ThrowIfNull(pack);
        return new FloatArrayCodec<T>(count, (v, d) => unpack(v, d), pack, equals);
    }

    /// <summary>Enums by name (flags as <c>"A, B"</c>).</summary>
    public static ValueCodec<TEnum> EnumOf<TEnum>() where TEnum : struct, Enum => EnumCache<TEnum>.Value;

    /// <summary>Resource references (<c>{"res": "key"}</c> or null).</summary>
    public static ValueCodec<TResource?> ResourceOf<TResource>() where TResource : Resource => ResourceCache<TResource>.Value;

    /// <summary>The resource of a handle, as <see cref="ResourceOf{TResource}"/> has it.</summary>
    public static ValueCodec<ResourceHandle<TResource>> HandleOf<TResource>() where TResource : Resource => HandleCodec<TResource>.Instance;

    /// <summary>A value, or null.</summary>
    public static ValueCodec<T?> NullableOf<T>(ValueCodec<T> value) where T : struct => new NullableCodec<T>(value);

    /// <summary>A struct as an object with the fields that differ from a new one.</summary>
    public static ValueCodec<T> StructOf<T>(Func<T> create, ComponentField<T>[] fields) where T : struct => new StructCodec<T>(create, fields);

    /// <summary>A JSON array of <paramref name="element"/> values; null lists are written as null.</summary>
    public static ValueCodec<List<T>> ListOf<T>(ValueCodec<T> element) => new ListCodec<T>(element);

    /// <summary>A JSON array of <paramref name="element"/> values; null arrays are written as null.</summary>
    public static ValueCodec<T[]> ArrayOf<T>(ValueCodec<T> element) => new ArrayCodec<T>(element);

    private static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0, 255);

    internal static void WriteFloat(Utf8JsonWriter writer, float value)
    {
        if (float.IsFinite(value))
            writer.WriteNumberValue(value);
        else
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }

    internal static float ReadFloat(JsonElement element) =>
        element.ValueKind == JsonValueKind.String
            ? float.Parse(element.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
            : element.GetSingle();

    private static class Cache<T>
    {
        public static ValueCodec<T>? Value;
    }

    private static class EnumCache<TEnum> where TEnum : struct, Enum
    {
        public static readonly ValueCodec<TEnum> Value = new EnumCodec<TEnum>();
    }

    private static class ResourceCache<TResource> where TResource : Resource
    {
        public static readonly ValueCodec<TResource?> Value = new ResourceCodec<TResource>();
    }

    private sealed class BooleanCodec : ValueCodec<bool>
    {
        public override void Write(Utf8JsonWriter writer, bool value, SerializationContext context) => writer.WriteBooleanValue(value);
        public override bool Read(JsonElement element, DeserializationContext context) => element.GetBoolean();
    }

    private sealed class IntegerCodec<T> : ValueCodec<T> where T : struct, IBinaryInteger<T>
    {
        public override void Write(Utf8JsonWriter writer, T value, SerializationContext context)
        {
            // Every integer type fits in decimal exactly, so one writer path covers all of them.
            writer.WriteNumberValue(decimal.CreateChecked(value));
        }

        public override T Read(JsonElement element, DeserializationContext context) => T.CreateChecked(element.GetDecimal());
    }

    private sealed class FloatCodec : ValueCodec<float>
    {
        public override void Write(Utf8JsonWriter writer, float value, SerializationContext context) => WriteFloat(writer, value);
        public override float Read(JsonElement element, DeserializationContext context) => ReadFloat(element);
    }

    private sealed class DoubleCodec : ValueCodec<double>
    {
        public override void Write(Utf8JsonWriter writer, double value, SerializationContext context)
        {
            if (double.IsFinite(value))
                writer.WriteNumberValue(value);
            else
                writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        }

        public override double Read(JsonElement element, DeserializationContext context) =>
            element.ValueKind == JsonValueKind.String
                ? double.Parse(element.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
                : element.GetDouble();
    }

    private sealed class StringCodec : ValueCodec<string>
    {
        public override void Write(Utf8JsonWriter writer, string value, SerializationContext context)
        {
            if (value is null)
                writer.WriteNullValue();
            else
                writer.WriteStringValue(value);
        }

        public override string Read(JsonElement element, DeserializationContext context) => element.GetString()!;
    }

    private sealed class EntityCodec : ValueCodec<Entity>
    {
        public override void Write(Utf8JsonWriter writer, Entity value, SerializationContext context)
        {
            if (value.IsNull || context.IdOf(value) is not { } id)
                writer.WriteNullValue();
            else
                writer.WriteStringValue(id);
        }

        public override Entity Read(JsonElement element, DeserializationContext context) =>
            element.ValueKind == JsonValueKind.Null ? default : context.FindEntity(element.GetString()!);
    }

    private sealed class AudioBusNameCodec : ValueCodec<AudioBusName>
    {
        public override void Write(Utf8JsonWriter writer, AudioBusName value, SerializationContext context) => writer.WriteStringValue(value.Value);
        public override AudioBusName Read(JsonElement element, DeserializationContext context) => AudioBusName.Of(element.GetString()!);
    }

    private sealed class StringNameCodec : ValueCodec<StringName>
    {
        public override void Write(Utf8JsonWriter writer, StringName value, SerializationContext context) => writer.WriteStringValue(value.Value);
        public override StringName Read(JsonElement element, DeserializationContext context) => StringName.Of(element.GetString()!);
    }

    private sealed class HandleCodec<TResource> : ValueCodec<ResourceHandle<TResource>> where TResource : Resource
    {
        public static readonly HandleCodec<TResource> Instance = new();

        public override void Write(Utf8JsonWriter writer, ResourceHandle<TResource> value, SerializationContext context) =>
            ResourceOf<TResource>().Write(writer, value.Value, context);

        public override ResourceHandle<TResource> Read(JsonElement element, DeserializationContext context)
        {
            if (ResourceOf<TResource>().Read(element, context) is not { } resource)
                return default;
            context.Keep(resource);
            return ResourceHandle.Of(resource);
        }

        public override bool ValueEquals(ResourceHandle<TResource> a, ResourceHandle<TResource> b) =>
            a == b || ResourceValueEquality.AreEqual(a.Value, b.Value);
    }

    private sealed class NullableCodec<T>(ValueCodec<T> inner) : ValueCodec<T?> where T : struct
    {
        public override void Write(Utf8JsonWriter writer, T? value, SerializationContext context)
        {
            if (value is { } some)
                inner.Write(writer, some, context);
            else
                writer.WriteNullValue();
        }

        public override T? Read(JsonElement element, DeserializationContext context) =>
            element.ValueKind == JsonValueKind.Null ? null : inner.Read(element, context);

        public override bool ValueEquals(T? a, T? b) => a is { } x && b is { } y ? inner.ValueEquals(x, y) : a.HasValue == b.HasValue;
    }

    private sealed class StructCodec<T>(Func<T> create, ComponentField<T>[] fields) : ValueCodec<T> where T : struct
    {
        public override void Write(Utf8JsonWriter writer, T value, SerializationContext context) =>
            StructFields.Write(fields, writer, value, create(), context);

        public override T Read(JsonElement element, DeserializationContext context)
        {
            var value = create();
            foreach (var field in element.EnumerateObject())
                StructFields.Read(fields, field.Name, field.Value, ref value, context, typeof(T).Name);
            return value;
        }

        public override bool ValueEquals(T a, T b) => Array.TrueForAll(fields, field => field.Same(a, b));
    }

    private sealed class NodePathCodec : ValueCodec<NodePath>
    {
        public override void Write(Utf8JsonWriter writer, NodePath value, SerializationContext context) => writer.WriteStringValue(value.Path);
        public override NodePath Read(JsonElement element, DeserializationContext context) => new(element.GetString() ?? string.Empty);
    }

    /// <summary>
    /// <typeparamref name="T"/>'s codec as a fixed number of floats, when it is a float-array codec (the built-in vectors,
    /// colours and transforms, and game types registered with <see cref="FloatArray{T}"/>): animation bindings (G1.1)
    /// read and write values through it. Null otherwise, or while only a deferred codec is registered.
    /// </summary>
    internal static IFloatVectorCodec<T>? FloatVector<T>() => Cache<T>.Value as IFloatVectorCodec<T>;

    private sealed class FloatArrayCodec<T>(int count, FloatArrayCodec<T>.Unpack unpack, Func<float[], T> pack, Func<T, T, bool>? equals = null)
        : ValueCodec<T>, IFloatVectorCodec<T>
    {
        [ThreadStatic]
        private static float[]? _scratch;

        public int Count => count;

        public void UnpackTo(T value, Span<float> destination) => unpack(value, destination);

        // `pack` takes an array: reuse one per thread (pack functions read it and keep nothing).
        public T PackFrom(ReadOnlySpan<float> source)
        {
            var scratch = _scratch is { } existing && existing.Length == count ? existing : _scratch = new float[count];
            source[..count].CopyTo(scratch);
            return pack(scratch);
        }

        public override bool ValueEquals(T a, T b) => equals?.Invoke(a, b) ?? base.ValueEquals(a, b);

        public delegate void Unpack(T value, Span<float> destination);

        public override void Write(Utf8JsonWriter writer, T value, SerializationContext context)
        {
            Span<float> values = stackalloc float[count];
            unpack(value, values);
            writer.WriteStartArray();
            foreach (var v in values)
                WriteFloat(writer, v);
            writer.WriteEndArray();
        }

        public override T Read(JsonElement element, DeserializationContext context)
        {
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != count)
                throw new JsonException($"Expected an array of {count} numbers for {typeof(T).Name}, got {element.ValueKind}.");
            var values = new float[count];
            var i = 0;
            foreach (var item in element.EnumerateArray())
                values[i++] = ReadFloat(item);
            return pack(values);
        }
    }

    // As FloatArrayCodec, without rounding.
    private sealed class DoubleArrayCodec<T>(int count, Func<T, int, double> part, Func<double[], T> pack) : ValueCodec<T>
    {
        public override void Write(Utf8JsonWriter writer, T value, SerializationContext context)
        {
            writer.WriteStartArray();
            for (var i = 0; i < count; i++)
                Cache<double>.Value!.Write(writer, part(value, i), context);
            writer.WriteEndArray();
        }

        public override T Read(JsonElement element, DeserializationContext context)
        {
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != count)
                throw new JsonException($"Expected an array of {count} numbers for {typeof(T).Name}, got {element.ValueKind}.");
            var values = new double[count];
            for (var i = 0; i < count; i++)
                values[i] = Cache<double>.Value!.Read(element[i], context);
            return pack(values);
        }
    }

    private sealed class EnumCodec<TEnum> : ValueCodec<TEnum> where TEnum : struct, Enum
    {
        public override void Write(Utf8JsonWriter writer, TEnum value, SerializationContext context) => writer.WriteStringValue(value.ToString());

        public override TEnum Read(JsonElement element, DeserializationContext context) =>
            element.ValueKind == JsonValueKind.Number
                ? (TEnum)Enum.ToObject(typeof(TEnum), element.GetInt64())
                : Enum.Parse<TEnum>(element.GetString()!);
    }

    private sealed class ResourceCodec<TResource> : ValueCodec<TResource?> where TResource : Resource
    {
        public override void Write(Utf8JsonWriter writer, TResource? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartObject();
            writer.WriteString("res", context.AddResource(value));
            writer.WriteEndObject();
        }

        public override TResource? Read(JsonElement element, DeserializationContext context)
        {
            if (element.ValueKind == JsonValueKind.Null)
                return null;
            if (element.ValueKind == JsonValueKind.Object && !element.TryGetProperty("res", out _) &&
                element.TryGetProperty("type", out var type) && type.GetString() is { Length: > 0 } typeName)
            {
                // A sub-resource created by a migration (PropertyBag.SetInlineResource).
                var inline = context.CreateInlineResource(typeName, element.TryGetProperty("props", out var props) ? props : default,
                    element.TryGetProperty("v", out var v) ? v.GetInt32() : 1);
                return inline as TResource
                       ?? throw new JsonException($"An inline {typeName} is not a {typeof(TResource).Name}.");
            }

            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("res", out var key))
                throw new JsonException($"Expected a resource reference {{\"res\": \"key\"}} for {typeof(TResource).Name}.");
            var resource = context.GetResource(key.GetString()!);
            // An unknown type (removed or not loaded yet) leaves the member empty; the resource table already warned.
            if (resource is MissingResource && !typeof(TResource).IsAssignableFrom(typeof(MissingResource)))
                return null;
            return resource as TResource
                   ?? throw new JsonException($"Resource '{key.GetString()}' is a {resource.GetType().Name}, not a {typeof(TResource).Name}.");
        }

        public override bool ValueEquals(TResource? a, TResource? b) => ResourceValueEquality.AreEqual(a, b);
    }

    private sealed class ListCodec<T>(ValueCodec<T> element) : ValueCodec<List<T>>
    {
        public override void Write(Utf8JsonWriter writer, List<T> value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartArray();
            foreach (var item in value)
                element.Write(writer, item, context);
            writer.WriteEndArray();
        }

        public override List<T> Read(JsonElement json, DeserializationContext context)
        {
            if (json.ValueKind == JsonValueKind.Null)
                return null!;
            var list = new List<T>(json.GetArrayLength());
            foreach (var item in json.EnumerateArray())
                list.Add(element.Read(item, context));
            return list;
        }

        public override bool ValueEquals(List<T> a, List<T> b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a is null || b is null || a.Count != b.Count)
                return false;
            for (var i = 0; i < a.Count; i++)
                if (!element.ValueEquals(a[i], b[i]))
                    return false;
            return true;
        }

        public override List<T> Copy(List<T> value, Func<object?, object?> map)
        {
            if (value is null)
                return null!;
            var copy = new List<T>(value.Count);
            foreach (var item in value)
                copy.Add((T)map(element.Copy(item, map))!);
            return copy;
        }
    }

    private sealed class ArrayCodec<T>(ValueCodec<T> element) : ValueCodec<T[]>
    {
        public override void Write(Utf8JsonWriter writer, T[] value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartArray();
            foreach (var item in value)
                element.Write(writer, item, context);
            writer.WriteEndArray();
        }

        public override T[] Read(JsonElement json, DeserializationContext context)
        {
            if (json.ValueKind == JsonValueKind.Null)
                return null!;
            var array = new T[json.GetArrayLength()];
            var i = 0;
            foreach (var item in json.EnumerateArray())
                array[i++] = element.Read(item, context);
            return array;
        }

        public override bool ValueEquals(T[] a, T[] b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a is null || b is null || a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
                if (!element.ValueEquals(a[i], b[i]))
                    return false;
            return true;
        }

        public override T[] Copy(T[] value, Func<object?, object?> map)
        {
            if (value is null)
                return null!;
            var copy = new T[value.Length];
            for (var i = 0; i < value.Length; i++)
                copy[i] = (T)map(element.Copy(value[i], map))!;
            return copy;
        }
    }
}

/// <summary>A codec that stores its value as a fixed number of floats (internal: animation bindings use it).</summary>
internal interface IFloatVectorCodec<T>
{
    int Count { get; }

    void UnpackTo(T value, Span<float> destination);

    T PackFrom(ReadOnlySpan<float> source);
}
