using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace MainframeEngine.Ecs;

/// <summary>
/// <c>--state-out</c>: everything <see cref="StateHash"/> counts, as JSON Lines, one component a line and by entity, so that
/// <c>mfe replay bisect</c> can say what is different between two runs:
/// <c>{"entity":"12:1","name":"player","component":"Health","hash":"9f2c41a07be3d118","fields":{"Left":"3"}}</c>.
/// </summary>
internal static unsafe class StateDump
{
    public static void Write(World world, Stream stream)
    {
        var generated = ComponentType<Generated>.Id;
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var json = new Utf8JsonWriter(buffer);
        var (seed, draws) = GameRandom.Position;
        WriteLine("", "", nameof(GameRandom), StateHash.OfRandom(), [
            new("Seed", seed.ToString(CultureInfo.InvariantCulture)), new("Draws", draws.ToString(CultureInfo.InvariantCulture))]);
        for (var index = 0; index < world.IndexCount; index++)
        {
            var entity = world.EntityAt(index);
            if (entity.IsNull)
                continue;
            var chunk = world.Locate(entity, out var row);
            var archetype = chunk.Archetype;
            if (archetype.Has(generated))
                continue;
            var name = WorldInspector.NameOf(world, entity);
            foreach (var (column, value) in Enumerable.Range(0, archetype.Ids.Length)
                .Select(column => (column, WorldInspector.DescribeExactly(world, entity, row, column)))
                .OrderBy(static component => component.Item2.Name, StringComparer.Ordinal))
            {
                var layout = StateLayout.Of(archetype.Ids[column]);
                var size = archetype.Sizes[column];
                ulong? hash = layout.IsEmpty ? null : StateHash.Column(chunk.Data + chunk.Offsets[column] + (row * size), 1, size, layout);
                WriteLine(string.Create(CultureInfo.InvariantCulture, $"{entity.Index}:{entity.Generation}"), name, value.Name, hash, value.Fields);
            }
        }

        void WriteLine(string entity, string name, string component, ulong? hash, ComponentFieldInfo[] fields)
        {
            json.WriteStartObject();
            json.WriteString("entity", entity);
            if (name.Length > 0)
                json.WriteString("name", name);
            json.WriteString("component", component);
            if (hash is { } known)
                json.WriteString("hash", known.ToString("x16", CultureInfo.InvariantCulture));
            json.WriteStartObject("fields");
            foreach (var field in fields)
                json.WriteString(field.Name, field.Value);
            json.WriteEndObject();
            json.WriteEndObject();
            json.Flush();
            stream.Write(buffer.WrittenSpan);
            stream.WriteByte((byte)'\n');
            buffer.ResetWrittenCount();
            json.Reset();
        }
    }
}
