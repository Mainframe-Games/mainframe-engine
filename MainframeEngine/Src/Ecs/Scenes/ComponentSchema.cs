using System.Reflection;
using System.Text.Json;
using MainframeEngine.Serialization;

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Lets scene files hold this component (docs/assets/entity-scenes.md): the generator writes how its public fields are read and saved.
    /// Properties and fields that are not public are left out, so they are the place for what is only true at run time. A component is
    /// called by the name of its struct; <see cref="TypeNameAttribute"/> gives it another. When fields change,
    /// <see cref="SerializedVersionAttribute"/> and <see cref="SerializedMigrationAttribute"/> bring old files along.
    /// </summary>
    [AttributeUsage(AttributeTargets.Struct, Inherited = false)]
    public sealed class ComponentAttribute : Attribute
    {
        /// <summary>The engine works out its value at run time: a file says that an entity has it, and nothing else.</summary>
        public bool Computed { get; set; }
    }
}

namespace MainframeEngine.Serialization
{
    using MainframeEngine.Ecs;

    /// <summary>One saved field of a component, or of a struct in one. Generated code makes them.</summary>
    /// <typeparam name="T">The struct.</typeparam>
    public abstract class ComponentField<T>(string name)
        where T : struct
    {
        /// <summary>The name of the field.</summary>
        public string Name { get; } = name;

        /// <summary>Reads the field into <paramref name="target"/>.</summary>
        public abstract void Read(JsonElement value, ref T target, DeserializationContext context);

        /// <summary>Whether the field is the same in both.</summary>
        public abstract bool Same(in T a, in T b);

        /// <summary>Writes the value of the field.</summary>
        public abstract void Write(Utf8JsonWriter writer, in T source, SerializationContext context);

        /// <summary>Gives <paramref name="to"/> the field of <paramref name="from"/>.</summary>
        internal abstract void Copy(in T from, ref T to);

        /// <summary>The field, or with <paramref name="part"/> one float of it, for an animation; null when its values cannot be animated.</summary>
        internal abstract FieldFloats<T>? AsFloats(int part);
    }

    /// <inheritdoc cref="ComponentField{T}"/>
    /// <typeparam name="T">The struct.</typeparam>
    /// <typeparam name="TValue">The type of the field.</typeparam>
    /// <param name="name">The name of the field.</param>
    /// <param name="get">Reads it.</param>
    /// <param name="set">Writes it.</param>
    /// <param name="codec">Its JSON.</param>
    public sealed class ComponentField<T, TValue>(string name, ComponentField<T, TValue>.Getter get, ComponentField<T, TValue>.Setter set, ValueCodec<TValue> codec)
        : ComponentField<T>(name)
        where T : struct
    {
        /// <summary>Reads the field.</summary>
        public delegate TValue Getter(in T source);

        /// <summary>Writes the field.</summary>
        public delegate void Setter(ref T target, TValue value);

        /// <inheritdoc/>
        public override void Read(JsonElement value, ref T target, DeserializationContext context) => set(ref target, codec.Read(value, context));

        /// <inheritdoc/>
        public override bool Same(in T a, in T b) => codec.ValueEquals(get(a), get(b));

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, in T source, SerializationContext context) => codec.Write(writer, get(source), context);

        /// <inheritdoc/>
        internal override void Copy(in T from, ref T to) => set(ref to, get(from));

        /// <inheritdoc/>
        internal override FieldFloats<T>? AsFloats(int part) =>
            AnimationValueOps.Get<TValue>() is { } ops && part < ops.Components ? new FieldFloats<T, TValue>(get, set, ops, part) : null;
    }

    /// <summary>How a component type is saved in a scene file. Generated for every struct with <see cref="ComponentAttribute"/>.</summary>
    public abstract class ComponentSchema
    {
        private readonly MigrationInfo[] _migrations;

        private protected ComponentSchema(string name, Type type, int version, MigrationInfo[] migrations)
        {
            Name = name;
            Type = type;
            Version = version;
            _migrations = migrations;
        }

        /// <summary>What files call it.</summary>
        public string Name { get; }

        /// <summary>The component type.</summary>
        public Type Type { get; }

        /// <summary>The version of its fields.</summary>
        public int Version { get; }

        /// <summary>The id of the component type.</summary>
        internal abstract int Component { get; }

        /// <summary>The names of its saved fields.</summary>
        internal abstract string[] FieldNames { get; }

        /// <summary>Whether it has a saved field of this name.</summary>
        internal abstract bool HasField(string name);

        /// <summary>A field of an entity's component for an animation, or one float of it; null when its values cannot be animated.</summary>
        internal abstract EntityValue? Bind(World world, Entity entity, string property, string field, int part);

        /// <summary>
        /// Gives an entity the component as a file has it. Fields that are not in the file keep the value of the entity's component, or for one
        /// that has none yet the value of a new one.
        /// </summary>
        internal abstract void Apply(World world, Entity entity, JsonElement fields, int version, DeserializationContext context, string where);

        /// <summary>Writes the fields of an entity's component that differ from a new one.</summary>
        internal abstract void Write(Utf8JsonWriter writer, World world, Entity entity, SerializationContext context);

        /// <summary>Writes the value of one field of an entity's component; null for one it does not have.</summary>
        internal abstract void WriteField(Utf8JsonWriter writer, World world, Entity entity, string name, SerializationContext context);

        /// <summary>A copy of an entity's component, for a tool that knows its type only at run time.</summary>
        internal abstract object Box(World world, Entity entity);

        /// <summary>Gives an entity a component from <see cref="Box"/>; a new one for null.</summary>
        internal abstract void Unbox(World world, Entity entity, object? value);

        /// <summary>Whether an entity's component is saved as that of <paramref name="other"/>, whose references mean those in <paramref name="meant"/>.</summary>
        internal abstract bool Same(World world, Entity entity, Entity other, Dictionary<Entity, Entity> meant);

        /// <summary>Writes the fields of an entity's component that differ from that of <paramref name="other"/>, whose references mean those in <paramref name="meant"/>.</summary>
        internal abstract void WriteChanges(Utf8JsonWriter writer, World world, Entity entity, Entity other, Dictionary<Entity, Entity> meant, SerializationContext context);

        /// <summary>Gives an entity of <paramref name="to"/> the component of one in <paramref name="from"/>, whose references mean those in <paramref name="meant"/>.</summary>
        internal abstract void Copy(World from, Entity source, World to, Entity target, Dictionary<Entity, Entity> meant);

        /// <summary>
        /// Gives an entity of <paramref name="to"/> the saved fields in which <paramref name="source"/> differs from <paramref name="without"/> (hot reload: what
        /// changed in the file). Its other fields stay as they are.
        /// </summary>
        /// <param name="from">The world of <paramref name="source"/> and <paramref name="without"/>.</param>
        /// <param name="source">The entity as it is now.</param>
        /// <param name="without">The entity as it was.</param>
        /// <param name="successors">What the references of <paramref name="without"/> mean.</param>
        /// <param name="to">Another world.</param>
        /// <param name="target">The entity to change. It has the component.</param>
        /// <param name="meant">What the references of <paramref name="source"/> mean in <paramref name="to"/>.</param>
        /// <returns>How many fields differ.</returns>
        internal abstract int CopyChanges(World from, Entity source, Entity without, Dictionary<Entity, Entity> successors, World to, Entity target, Dictionary<Entity, Entity> meant);

        /// <summary>Takes the component from an entity; false when it had none.</summary>
        internal abstract bool Remove(World world, Entity entity);

        /// <summary>The fields of a file, as this version has them.</summary>
        private protected IEnumerable<(string Name, JsonElement Value)> Upgrade(JsonElement fields, int version, string where)
        {
            if (fields.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{where}: {Name} must be an object with its fields.");
            if (version > Version)
                throw new InvalidDataException($"{where}: {Name} was saved with version {version}; this build has version {Version}.");
            if (version == Version)
                return fields.EnumerateObject().Select(static field => (field.Name, field.Value));

            var bag = new PropertyBag(fields);
            for (; version < Version; version++)
            {
                var from = version;
                var migration = Array.Find(_migrations, migration => migration.FromVersion == from)
                    ?? throw new InvalidDataException($"{where}: {Name} has no [SerializedMigration({from})].");
                migration.Migrate(bag);
            }

            return bag.Entries.Select(static field => (field.Key, field.Value));
        }
    }

    /// <inheritdoc cref="ComponentSchema"/>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="name">What files call it.</param>
    /// <param name="create">A new one, with the values that a file may leave out.</param>
    /// <param name="fields">Its saved fields.</param>
    /// <param name="version">The version of its fields.</param>
    /// <param name="migrations">The steps from older versions.</param>
    public sealed class ComponentSchema<T>(string name, Func<T> create, ComponentField<T>[] fields, int version, MigrationInfo[] migrations)
        : ComponentSchema(name, typeof(T), version, migrations)
        where T : unmanaged
    {
        internal override int Component => ComponentType<T>.Id;

        internal override string[] FieldNames { get; } = Array.ConvertAll(fields, static field => field.Name);

        internal override bool HasField(string name) => Array.Exists(fields, field => field.Name == name);

        internal override EntityValue? Bind(World world, Entity entity, string property, string field, int part) =>
            Array.Find(fields, each => each.Name == field)?.AsFloats(part) is { } floats ? new EntityValue<T>(world, entity, property, floats) : null;

        internal override void Apply(World world, Entity entity, JsonElement value, int version, DeserializationContext context, string where)
        {
            var component = world.TryGet<T>(entity, out var existing) ? existing : create();
            foreach (var (field, json) in Upgrade(value, version, where))
                StructFields.Read(fields, field, json, ref component, context, $"{where}: {Name}");
            if (world.Has<T>(entity))
                world.Set(entity, component);
            else
                world.Add(entity, component);
        }

        internal override void Write(Utf8JsonWriter writer, World world, Entity entity, SerializationContext context)
        {
            if (ComponentType<T>.IsTag)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
                return;
            }

            StructFields.Write(fields, writer, world.Read<T>(entity), create(), context);
        }

        internal override void WriteField(Utf8JsonWriter writer, World world, Entity entity, string name, SerializationContext context)
        {
            foreach (var field in fields) // no lambda: a watched field is written while the game runs, and must allocate nothing
            {
                if (field.Name != name)
                    continue;
                field.Write(writer, world.Read<T>(entity), context);
                return;
            }

            writer.WriteNullValue();
        }

        internal override object Box(World world, Entity entity) => ComponentType<T>.IsTag ? default(T) : world.Read<T>(entity);

        internal override void Unbox(World world, Entity entity, object? value) => world.Add(entity, value is null ? create() : (T)value);

        internal override bool Same(World world, Entity entity, Entity other, Dictionary<Entity, Entity> meant)
        {
            if (ComponentType<T>.IsTag)
                return true;
            var (value, without) = (world.Read<T>(entity), Meant(world, other, meant));
            return Array.TrueForAll(fields, field => field.Same(value, without));
        }

        internal override void WriteChanges(Utf8JsonWriter writer, World world, Entity entity, Entity other, Dictionary<Entity, Entity> meant, SerializationContext context) =>
            StructFields.Write(fields, writer, world.Read<T>(entity), Meant(world, other, meant), context);

        internal override void Copy(World from, Entity source, World to, Entity target, Dictionary<Entity, Entity> meant) =>
            to.Add(target, ComponentType<T>.IsTag ? default : Meant(from, source, meant));

        internal override int CopyChanges(World from, Entity source, Entity without, Dictionary<Entity, Entity> successors, World to, Entity target, Dictionary<Entity, Entity> meant)
        {
            if (ComponentType<T>.IsTag)
                return 0;
            var (now, before) = (from.Read<T>(source), Meant(from, without, successors));
            var changed = Array.FindAll(fields, field => !field.Same(now, before));
            if (changed.Length == 0)
                return 0;
            var value = Meant(from, source, meant);
            var result = to.Read<T>(target);
            foreach (var field in changed)
                field.Copy(value, ref result);
            to.Set(target, result);
            return changed.Length;
        }

        internal override bool Remove(World world, Entity entity) => world.Remove<T>(entity);

        private static unsafe T Meant(World world, Entity other, Dictionary<Entity, Entity> meant)
        {
            var component = world.Read<T>(other);
            foreach (var offset in ComponentRegistry.Info(ComponentType<T>.Id).EntityOffsets)
            {
                ref var reference = ref *(Entity*)((byte*)&component + offset);
                reference = meant.GetValueOrDefault(reference, reference);
            }

            return component;
        }
    }

    /// <summary>A struct as an object with the fields that differ from a new one.</summary>
    internal static class StructFields
    {
        public static void Read<T>(ComponentField<T>[] fields, string name, JsonElement value, ref T target, DeserializationContext context, string where)
            where T : struct
        {
            var field = Array.Find(fields, field => field.Name == name)
                ?? throw new InvalidDataException($"{where} has no field '{name}'. It has: {string.Join(", ", fields.Select(static field => field.Name))}.");
            try
            {
                field.Read(value, ref target, context);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException
                                          or InvalidCastException or OverflowException or KeyNotFoundException)
            {
                throw new InvalidDataException($"{where}.{name} cannot be read: {e.Message}", e);
            }
        }

        public static void Write<T>(ComponentField<T>[] fields, Utf8JsonWriter writer, in T value, in T without, SerializationContext context)
            where T : struct
        {
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                if (field.Same(value, without))
                    continue;
                writer.WritePropertyName(field.Name);
                field.Write(writer, value, context);
            }

            writer.WriteEndObject();
        }
    }

    /// <summary>The component types that scene files can hold. Assemblies register theirs when they load.</summary>
    public static class ComponentSchemas
    {
        private static readonly Lock s_lock = new();
        private static readonly Dictionary<string, ComponentSchema> s_byName = new(StringComparer.Ordinal);
        private static readonly Dictionary<Type, ComponentSchema> s_byType = [];

        /// <summary>Adds a schema; generated code calls it. The same type from a newer load of its assembly replaces the old one.</summary>
        /// <exception cref="InvalidOperationException">Another type has the name.</exception>
        public static void Register(ComponentSchema schema)
        {
            ArgumentNullException.ThrowIfNull(schema);
            lock (s_lock)
            {
                if (s_byName.TryGetValue(schema.Name, out var existing) && existing.Type != schema.Type)
                {
                    if (existing.Type.FullName != schema.Type.FullName || existing.Type.Assembly == schema.Type.Assembly)
                    {
                        throw new InvalidOperationException(
                            $"Component name '{schema.Name}' is used by both {existing.Type.FullName} and {schema.Type.FullName}; rename one or add [TypeName(\"...\")].");
                    }

                    s_byType.Remove(existing.Type);
                }

                s_byName[schema.Name] = schema;
                s_byType[schema.Type] = schema;
            }
        }

        /// <summary>The component type that files call <paramref name="name"/>, or null.</summary>
        public static ComponentSchema? Find(string name)
        {
            lock (s_lock)
            {
                if (s_byName.TryGetValue(name, out var schema))
                    return schema;
            }

            TypeRegistry.InitializeLoadedAssemblies(); // a game assembly nothing has used yet
            lock (s_lock)
                return s_byName.GetValueOrDefault(name);
        }

        /// <summary>The schema of a component type; null for one without <see cref="ComponentAttribute"/>.</summary>
        public static ComponentSchema? Find(Type type)
        {
            lock (s_lock)
                return s_byType.GetValueOrDefault(type);
        }

        /// <summary>Every schema, by name.</summary>
        public static IReadOnlyList<ComponentSchema> All
        {
            get
            {
                lock (s_lock)
                    return [.. s_byName.Values.OrderBy(static schema => schema.Name, StringComparer.Ordinal)];
            }
        }

        internal static void UnregisterAssembly(Assembly assembly)
        {
            ComponentRegistry.Forget(assembly);
            lock (s_lock)
            {
                foreach (var schema in s_byType.Values.Where(schema => schema.Type.Assembly == assembly).ToArray())
                {
                    s_byType.Remove(schema.Type);
                    if (s_byName.GetValueOrDefault(schema.Name) == schema)
                        s_byName.Remove(schema.Name);
                }
            }
        }
    }
}
