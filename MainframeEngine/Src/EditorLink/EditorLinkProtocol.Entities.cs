using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using MainframeEngine.Ecs;

namespace MainframeEngine.EditorLink;

/// <summary>An entity in a list: its handle and what the scene file calls it, or nothing.</summary>
public readonly record struct EditorLinkEntity(Entity Entity, string Name);

/// <summary>One entity and its components, which are none when it has gone.</summary>
public sealed record EditorLinkEntityValues(Entity Entity, string Name, ComponentValueInfo[] Components);

// Protocol 7: the world's entities.
public static partial class EditorLinkProtocol
{
    /// <summary>The first version with entities. Send their commands to no older game, which would drop its link.</summary>
    public const int EntitiesVersion = 7;

    /// <summary>Archetypes one message carries at most.</summary>
    public const int MaxArchetypes = 200;

    /// <summary>Entities one message carries at most.</summary>
    public const int MaxEntities = 1000;

    // Three bytes to a character at worst: with these, the largest message of each kind is under MaxFrameLength.
    private const int MaxValueLength = 256;
    private const int MaxArchetypeLength = 1024;
    private const int MaxComponents = 256; // that the ECS allows an entity
    private const int MaxFields = 450;

    public static void WriteArchetypes(ArrayBufferWriter<byte> output, ReadOnlySpan<ArchetypeInfo> archetypes)
    {
        archetypes = archetypes[..Math.Min(archetypes.Length, MaxArchetypes)];
        var w = new FrameWriter(output, EditorLinkMessageType.Archetypes);
        w.Int32(archetypes.Length);
        foreach (var archetype in archetypes)
        {
            w.Int32(archetype.Id);
            w.Int32(archetype.Entities);
            w.Int32(archetype.Chunks);
            w.Int64(archetype.Bytes);
            w.String(CutTo(archetype.Components, MaxArchetypeLength));
        }

        w.Finish();
    }

    public static void WriteEntities(ArrayBufferWriter<byte> output, ReadOnlySpan<EditorLinkEntity> entities)
    {
        entities = entities[..Math.Min(entities.Length, MaxEntities)];
        var w = new FrameWriter(output, EditorLinkMessageType.Entities);
        w.Int32(entities.Length);
        foreach (var (entity, name) in entities)
        {
            w.UInt64(entity.Bits);
            w.String(CutTo(name, MaxValueLength));
        }

        w.Finish();
    }

    /// <summary>Writes an entity; the fields past the first <see cref="MaxFields"/> are left out.</summary>
    public static void WriteEntity(ArrayBufferWriter<byte> output, EditorLinkEntityValues entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var w = new FrameWriter(output, EditorLinkMessageType.Entity);
        w.UInt64(entity.Entity.Bits);
        w.String(CutTo(entity.Name, MaxValueLength));
        w.Int32(entity.Components.Length);
        var room = MaxFields;
        foreach (var component in entity.Components)
        {
            var fields = component.Fields.AsSpan(0, Math.Min(component.Fields.Length, room));
            room -= fields.Length;
            w.String(CutTo(component.Name, MaxValueLength));
            w.Int32(fields.Length);
            foreach (var field in fields)
            {
                w.String(CutTo(field.Name, MaxValueLength));
                w.String(CutTo(field.Value, MaxValueLength));
                w.UInt64(field.Entity.Bits);
            }
        }

        w.Finish();
    }

    private static string CutTo(string text, int length) => text.Length <= length ? text : string.Concat(text.AsSpan(0, length - 1), "…");

    private static bool TryDecodeArchetypes(ref FrameReader r, [NotNullWhen(true)] out ArchetypeInfo[]? archetypes)
    {
        archetypes = null;
        if (!r.Int32(out var count) || count is < 0 or > MaxArchetypes)
            return false;
        var found = new ArchetypeInfo[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.Int32(out var id) || !r.Int32(out var entities) || !r.Int32(out var chunks) || !r.Int64(out var bytes) || !r.String(out var components))
                return false;
            found[i] = new ArchetypeInfo(id, components, entities, chunks, bytes);
        }

        archetypes = found;
        return true;
    }

    private static bool TryDecodeEntities(ref FrameReader r, [NotNullWhen(true)] out EditorLinkEntity[]? entities)
    {
        entities = null;
        if (!r.Int32(out var count) || count is < 0 or > MaxEntities)
            return false;
        var found = new EditorLinkEntity[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.UInt64(out var bits) || !r.String(out var name))
                return false;
            found[i] = new EditorLinkEntity(Entity.FromBits(bits), name);
        }

        entities = found;
        return true;
    }

    private static bool TryDecodeEntity(ref FrameReader r, [NotNullWhen(true)] out EditorLinkEntityValues? entity)
    {
        entity = null;
        if (!r.UInt64(out var bits) || !r.String(out var name) || !r.Int32(out var count) || count is < 0 or > MaxComponents)
            return false;
        var components = new ComponentValueInfo[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.String(out var component) || !r.Int32(out var fieldCount) || fieldCount is < 0 or > MaxFields)
                return false;
            var fields = new ComponentFieldInfo[fieldCount];
            for (var f = 0; f < fieldCount; f++)
            {
                if (!r.String(out var field) || !r.String(out var value) || !r.UInt64(out var named))
                    return false;
                fields[f] = new ComponentFieldInfo(field, value, Entity.FromBits(named));
            }

            components[i] = new ComponentValueInfo(component, fields);
        }

        entity = new EditorLinkEntityValues(Entity.FromBits(bits), name, components);
        return true;
    }
}
