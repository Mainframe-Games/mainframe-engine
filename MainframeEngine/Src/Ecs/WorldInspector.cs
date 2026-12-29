using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>The entities with one set of components.</summary>
/// <param name="Id">What the world calls the set; it stays the same.</param>
/// <param name="Components">Its components, by name.</param>
/// <param name="Entities">How many entities have it.</param>
/// <param name="Chunks">Chunks they are in.</param>
/// <param name="Bytes">Memory of these chunks.</param>
public readonly record struct ArchetypeInfo(int Id, string Components, int Entities, int Chunks, long Bytes);

/// <summary>A field of a component as text.</summary>
/// <param name="Name">The field.</param>
/// <param name="Value">What is in it.</param>
/// <param name="Entity">The entity it names, or null.</param>
public readonly record struct ComponentFieldInfo(string Name, string Value, Entity Entity = default);

/// <summary>A component of one entity.</summary>
/// <param name="Name">The name of its type.</param>
/// <param name="Fields">Its fields, private ones as well; none for a tag.</param>
public readonly record struct ComponentValueInfo(string Name, ComponentFieldInfo[] Fields);

/// <summary>
/// What is in a <see cref="World"/>, in words: for the dev overlay's Entities panel, the editor link and a game's own tools (docs/tools/dev-overlay.md#entities).
/// It only reads, and it allocates: call it for people, not in a system.
/// </summary>
public static class WorldInspector
{
    private const int NestedDepth = 2;
    private const string Rounded = "0.###";
    private const string Exact = "R";

    /// <summary>Every set of components that has entities, the most common first.</summary>
    public static ArchetypeInfo[] Archetypes(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var found = new Dictionary<Archetype, ArchetypeInfo>();
        for (var i = 0; i < world.Archetypes.Count; i++)
        {
            var archetype = world.Archetypes[i];
            if (!archetype.IsGroup)
                found[archetype] = new ArchetypeInfo(i, archetype.Describe(), 0, 0, 0);
        }

        foreach (var archetype in world.Archetypes)
        {
            var info = found[archetype.Ungrouped];
            var bytes = 0L;
            foreach (var chunk in archetype.Chunks.AsSpan(0, archetype.ChunkCount))
                bytes += chunk.IsLarge ? Chunk.LargeBytes : Chunk.SmallBytes;
            found[archetype.Ungrouped] = info with { Entities = info.Entities + archetype.EntityCount, Chunks = info.Chunks + archetype.ChunkCount, Bytes = info.Bytes + bytes };
        }

        return [.. found.Values.Where(static info => info.Entities > 0).OrderByDescending(static info => info.Entities).ThenBy(static info => info.Id)];
    }

    /// <summary>Fills <paramref name="entities"/> with those of one archetype, or of all.</summary>
    /// <param name="world">The world.</param>
    /// <param name="archetype"><see cref="ArchetypeInfo.Id"/>, or -1 for all.</param>
    /// <param name="skip">How many to pass over first.</param>
    /// <param name="entities">Where they go.</param>
    /// <returns>How many were written.</returns>
    public static int Entities(World world, int archetype, int skip, Span<Entity> entities)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        var wanted = (uint)archetype < (uint)world.Archetypes.Count ? world.Archetypes[archetype] : null;
        var count = 0;
        if (wanted is null && archetype != -1)
            return 0;
        foreach (var each in world.Archetypes)
        {
            if (wanted is not null && !ReferenceEquals(each.Ungrouped, wanted))
                continue;
            if (skip >= each.EntityCount)
            {
                skip -= each.EntityCount;
                continue;
            }

            foreach (var chunk in each.Chunks.AsSpan(0, each.ChunkCount))
            {
                var rows = new ChunkView(chunk, world.ChangeTick).Entities;
                var from = Math.Min(skip, rows.Length);
                skip -= from;
                rows = rows[from..];
                rows = rows[..Math.Min(rows.Length, entities.Length - count)];
                rows.CopyTo(entities[count..]);
                count += rows.Length;
                if (count == entities.Length)
                    return count;
            }
        }

        return count;
    }

    /// <summary>What the scene file calls an entity of the current scene; empty for others.</summary>
    public static string NameOf(World world, Entity entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.HasResource<SceneEntities>() ? world.Resource<SceneEntities>().NameOf(entity) : "";
    }

    /// <summary>The components of an entity with their values; empty when it is not alive.</summary>
    public static ComponentValueInfo[] Describe(World world, Entity entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.IsAlive(entity))
            return [];
        var archetype = world.Locate(entity, out var row).Archetype;
        var components = new ComponentValueInfo[archetype.Ids.Length];
        for (var column = 0; column < components.Length; column++)
        {
            components[column] = Describe(world, entity, row, column, Rounded);
        }

        Array.Sort(components, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return components;
    }

    /// <summary>One component of the entity in <paramref name="row"/> of its chunk, with every number to its last digit.</summary>
    internal static ComponentValueInfo DescribeExactly(World world, Entity entity, int row, int column) => Describe(world, entity, row, column, Exact);

    private static ComponentValueInfo Describe(World world, Entity entity, int row, int column, string format)
    {
        var archetype = world.Locate(entity, out _).Archetype;
        var type = ComponentRegistry.Info(archetype.Ids[column]).Type;
        return new ComponentValueInfo(NameOf(type), archetype.Sizes[column] == 0 ? [] : FieldsOf(world, type, Box(world, entity, row, column, type), format));
    }

    private static unsafe object Box(World world, Entity entity, int row, int column, Type type)
    {
        var chunk = world.Locate(entity, out _);
        return RuntimeHelpers.Box(ref chunk.Data[chunk.Offsets[column] + (row * chunk.Archetype.Sizes[column])], type.TypeHandle)!;
    }

    private static ComponentFieldInfo[] FieldsOf(World world, Type type, object value, string format) => Array.ConvertAll(
        Fields(type),
        field =>
        {
            var content = field.GetValue(value);
            var entity = content switch { Entity it => it, Parent parent => parent.Value, _ => default };
            return new ComponentFieldInfo(NameOf(field), Text(world, content, NestedDepth, format), entity);
        });

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only for people to read: a field that a trimmed game no longer has metadata of is left out.")]
    private static FieldInfo[] Fields(Type type) => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    // A property's field is called <Name>k__BackingField.
    private static string NameOf(FieldInfo field) =>
        field.Name is ['<', .. var rest] && rest.IndexOf('>') is > 0 and var end ? rest[..end] : field.Name.TrimStart('_');

    /// <summary>What a component or resource type is called: <c>Events&lt;Hit&gt;</c> for a generic one.</summary>
    internal static string NameOf(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;
        var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
        return $"{(tick < 0 ? type.Name : type.Name[..tick])}<{string.Join(", ", type.GetGenericArguments().Select(NameOf))}>";
    }

    private static string Text(World world, object? value, int depth, string format)
    {
        switch (value)
        {
            case null:
                return "null";
            case Entity entity:
                return !entity.IsNull && NameOf(world, entity) is { Length: > 0 } name ? $"{entity} {name}" : entity.ToString();
            case float number:
                return Text(number, format);
            case double number:
                return number.ToString(format, CultureInfo.InvariantCulture);
            case bool flag:
                return flag ? "true" : "false";
            case Vector2 v:
                return $"{Text(v.X, format)}, {Text(v.Y, format)}";
            case Vector3 v:
                return $"{Text(v.X, format)}, {Text(v.Y, format)}, {Text(v.Z, format)}";
            case Vector2D v:
                return $"{v.X.ToString(format, CultureInfo.InvariantCulture)}, {v.Y.ToString(format, CultureInfo.InvariantCulture)}";
            case Vector3D v:
                return $"{v.X.ToString(format, CultureInfo.InvariantCulture)}, {v.Y.ToString(format, CultureInfo.InvariantCulture)}, {v.Z.ToString(format, CultureInfo.InvariantCulture)}";
            case Vector4 v:
                return $"{Text(v.X, format)}, {Text(v.Y, format)}, {Text(v.Z, format)}, {Text(v.W, format)}";
            case Quaternion v:
                return $"{Text(v.X, format)}, {Text(v.Y, format)}, {Text(v.Z, format)}, {Text(v.W, format)}";
            case Enum:
                return value.ToString() ?? "";
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        var type = value.GetType();
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } array)
            return $"[{array.Length}]";
        var text = value.ToString() ?? "";
        if (text != type.ToString() || depth == 0)
            return text;
        return $"{{ {string.Join(", ", Fields(type).Select(field => $"{NameOf(field)}: {Text(world, field.GetValue(value), depth - 1, format)}"))} }}";
    }

    private static string Text(float value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
}
