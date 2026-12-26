using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MainframeEngine;

/// <summary>
/// One storage buffer a compute kernel declares: its name in the Slang source, its binding in set 0, and whether the
/// kernel can only read it (<c>StructuredBuffer</c>, <c>ByteAddressBuffer</c>) or can write it too (the <c>RW</c> forms).
/// </summary>
public sealed record ComputeBufferSlot(string Name, int Binding, bool ReadOnly);

/// <summary>One texture a compute kernel writes (<c>RWTexture2D&lt;float4&gt;</c>): its name, its binding in set 0 and the format it declares.</summary>
public sealed record ComputeTextureSlot(string Name, int Binding, ComputeTextureFormat Format);

/// <summary>
/// What the engine needs about a built compute kernel without slangc (docs/shaders/compute.md): its storage buffers, the
/// textures it writes, its push block's size and its thread-group size. mf-shaders writes it next to the SPIR-V as
/// <c>x.comp.slang.mflayout.json</c> (<see cref="Write"/>); <see cref="ComputeShader"/> reads it (<see cref="Read"/>).
/// </summary>
public sealed record ComputeShaderLayout(IReadOnlyList<ComputeBufferSlot> Buffers, int PushSize, int GroupSizeX, int GroupSizeY, int GroupSizeZ)
{
    /// <summary>The largest push block a kernel may declare (the Vulkan minimum guarantee; M11's push data limit).</summary>
    public const int MaxPushSize = 128;

    // The layout file's version: 2 only when the kernel writes textures, so a kernel without them builds to the same bytes as before.
    private const int BuffersFormat = 1, TexturesFormat = 2;

    /// <summary>The textures the kernel writes, by binding.</summary>
    public IReadOnlyList<ComputeTextureSlot> Textures { get; init; } = [];

    /// <summary>The texture slot named <paramref name="name"/>, or null.</summary>
    public ComputeTextureSlot? FindTexture(string name)
    {
        foreach (var slot in Textures)
            if (slot.Name == name)
                return slot;
        return null;
    }

    /// <summary>The buffer slot named <paramref name="name"/>, or null.</summary>
    public ComputeBufferSlot? Find(string name)
    {
        foreach (var slot in Buffers)
            if (slot.Name == name)
                return slot;
        return null;
    }

    /// <summary>
    /// The layout from slangc's <c>-reflection-json</c> output for one compute entry point. Only storage buffers and
    /// written 2D textures in set 0 and one push block are supported.
    /// </summary>
    /// <exception cref="FormatException">The kernel declares something else, or its push block is over <see cref="MaxPushSize"/>.</exception>
    public static ComputeShaderLayout FromReflection(string json, string name)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var buffers = new List<ComputeBufferSlot>();
        var textures = new List<ComputeTextureSlot>();
        var push = 0;
        foreach (var p in root.GetProperty("parameters").EnumerateArray())
        {
            var paramName = p.GetProperty("name").GetString()!;
            var binding = p.GetProperty("binding");
            var kind = binding.GetProperty("kind").GetString();
            var type = p.GetProperty("type");
            if (kind == "pushConstantBuffer")
            {
                push = type.GetProperty("elementVarLayout").GetProperty("binding").GetProperty("size").GetInt32();
                continue;
            }

            var shape = type.TryGetProperty("baseShape", out var s) ? s.GetString() : null;
            var readOnly = !type.TryGetProperty("access", out var access) || access.GetString() == "read";
            var writtenTexture = shape == "texture2D" && !readOnly && !type.TryGetProperty("array", out _);
            if (kind != "descriptorTableSlot" || type.GetProperty("kind").GetString() != "resource"
                || !(shape is "structuredBuffer" or "byteAddressBuffer" || writtenTexture))
                throw new FormatException($"{name}: '{paramName}' is not a storage buffer or a RWTexture2D; compute kernels bind those and one push block only.");
            if (binding.TryGetProperty("space", out var space) && space.GetInt32() != 0)
                throw new FormatException($"{name}: '{paramName}' is in descriptor set {space.GetInt32().ToString(CultureInfo.InvariantCulture)}; compute kernels use set 0 only.");
            var index = binding.GetProperty("index").GetInt32();
            if (writtenTexture)
                textures.Add(new ComputeTextureSlot(paramName, index, TextureFormat(p, paramName, name)));
            else
                buffers.Add(new ComputeBufferSlot(paramName, index, readOnly));
        }

        if (push > MaxPushSize)
            throw new FormatException($"{name}: the push block is {push.ToString(CultureInfo.InvariantCulture)} bytes; at most {MaxPushSize.ToString(CultureInfo.InvariantCulture)}.");
        var entries = root.GetProperty("entryPoints");
        if (entries.GetArrayLength() != 1 || entries[0].GetProperty("stage").GetString() != "compute")
            throw new FormatException($"{name}: a compute kernel has exactly one [shader(\"compute\")] entry point.");
        var group = entries[0].GetProperty("threadGroupSize");
        buffers.Sort((a, b) => a.Binding.CompareTo(b.Binding));
        textures.Sort((a, b) => a.Binding.CompareTo(b.Binding));
        return new ComputeShaderLayout(buffers, push, group[0].GetInt32(), group[1].GetInt32(), group[2].GetInt32()) { Textures = textures };
    }

    // A declared format is required: without one the SPIR-V needs a device feature Vulkan does not promise.
    private static ComputeTextureFormat TextureFormat(JsonElement parameter, string texture, string name) =>
        (parameter.TryGetProperty("format", out var format) ? format.GetString() : null) switch
        {
            "rgba16f" => ComputeTextureFormat.Rgba16Float,
            var other => throw new FormatException($"{name}: '{texture}' declares {(other is null ? "no format" : $"the format {other}")}; write [[vk::image_format(\"rgba16f\")]] before it."),
        };

    /// <summary>The layout as JSON (stable order, so a rebuild of an unchanged kernel writes the same bytes).</summary>
    public string Write()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("format", Textures.Count > 0 ? TexturesFormat : BuffersFormat);
            w.WriteString("kind", "compute");
            w.WriteNumber("pushSize", PushSize);
            w.WriteStartArray("groupSize");
            w.WriteNumberValue(GroupSizeX);
            w.WriteNumberValue(GroupSizeY);
            w.WriteNumberValue(GroupSizeZ);
            w.WriteEndArray();
            w.WriteStartArray("buffers");
            foreach (var b in Buffers)
            {
                w.WriteStartObject();
                w.WriteString("name", b.Name);
                w.WriteNumber("binding", b.Binding);
                w.WriteBoolean("readOnly", b.ReadOnly);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            if (Textures.Count > 0)
            {
                w.WriteStartArray("textures");
                foreach (var t in Textures)
                {
                    w.WriteStartObject();
                    w.WriteString("name", t.Name);
                    w.WriteNumber("binding", t.Binding);
                    w.WriteString("format", t.Format switch
                    {
                        ComputeTextureFormat.Rgba16Float => "rgba16f",
                        _ => throw new InvalidOperationException($"No name for {t.Format}."),
                    });
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>Reads a layout <see cref="Write"/> wrote.</summary>
    /// <exception cref="FormatException">Not a compute layout of a format this engine reads.</exception>
    public static ComputeShaderLayout Read(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var version = root.GetProperty("format").GetInt32();
            if (version is not (BuffersFormat or TexturesFormat) || root.GetProperty("kind").GetString() != "compute")
                throw new FormatException($"{name}: not a compute layout of format {BuffersFormat} or {TexturesFormat}; rebuild the kernel.");
            var group = root.GetProperty("groupSize");
            var buffers = root.GetProperty("buffers").EnumerateArray().Select(b => new ComputeBufferSlot(
                b.GetProperty("name").GetString()!, b.GetProperty("binding").GetInt32(), b.GetProperty("readOnly").GetBoolean())).ToList();
            List<ComputeTextureSlot> textures = version < TexturesFormat ? [] : root.GetProperty("textures").EnumerateArray().Select(t => new ComputeTextureSlot(
                t.GetProperty("name").GetString()!, t.GetProperty("binding").GetInt32(), TextureFormat(t, t.GetProperty("name").GetString()!, name))).ToList();
            return new ComputeShaderLayout(buffers, root.GetProperty("pushSize").GetInt32(), group[0].GetInt32(), group[1].GetInt32(), group[2].GetInt32()) { Textures = textures };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new FormatException($"{name}: the compute layout does not read ({e.Message}); rebuild the kernel.", e);
        }
    }

    /// <summary>Equal by value, buffers included (records compare lists by reference).</summary>
    public bool SameAs(ComputeShaderLayout other) =>
        PushSize == other.PushSize && GroupSizeX == other.GroupSizeX && GroupSizeY == other.GroupSizeY && GroupSizeZ == other.GroupSizeZ
        && Buffers.SequenceEqual(other.Buffers) && Textures.SequenceEqual(other.Textures);
}
