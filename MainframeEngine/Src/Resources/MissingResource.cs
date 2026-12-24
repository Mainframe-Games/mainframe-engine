using System.Text.Json;

namespace MainframeEngine;

/// <summary>Stands in for a resource whose type is not registered (a class was renamed or deleted, or its assembly is not loaded). It keeps the type name and the properties of the file, so saving again loses nothing.</summary>
[EditorIcon("help-hexagon")]
public sealed class MissingResource : Resource
{
    public MissingResource()
        : this(string.Empty, 1, default)
    {
    }

    internal MissingResource(string originalType, int version, JsonElement properties)
    {
        OriginalType = originalType;
        Version = version;
        RawProperties = properties.ValueKind == JsonValueKind.Undefined ? default : properties.Clone();
    }

    public string OriginalType { get; }

    public int Version { get; }

    public JsonElement RawProperties { get; }

    /// <summary>Resources the raw properties reference, kept so saving writes them again.</summary>
    internal IReadOnlyDictionary<string, Resource>? ResourceReferences { get; set; }
}
