using System.Buffers;
using System.Text.Json;

namespace MainframeEngine.Serialization;

/// <summary>
/// Writes a <c>.mfres</c> document, and what a <c>.mfscene</c> has in common with it: properties equal to the type's default are skipped; resources are collected into the
/// file's table (inline) or referenced by UID (external), under keys that stay the same from save to save.
/// </summary>
internal sealed partial class SceneWriter : SerializationContext
{
    // The discovery pass writes fragments (several top-level values) to a null stream.
    private static readonly JsonWriterOptions DiscoveryOptions = new() { SkipValidation = true };

    private readonly List<Resource> _resources = [];

    /// <summary>What was written, or referred to.</summary>
    internal IReadOnlyList<Resource> Resources => _resources;

    private readonly Dictionary<Resource, string> _keys = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _usedKeys = new(StringComparer.Ordinal);
    private readonly AssetDatabase _assets = AssetDatabase.Current;

    // Where the value being written lives (the name of an entity or a resource key, and the member): the seed of a new resource's key.
    private string _siteOwner = string.Empty;
    private string _siteMember = string.Empty;

    public override string AddResource(Resource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (_keys.TryGetValue(resource, out var key))
            return key;

        key = NewKey(resource);
        _keys[resource] = key;
        _usedKeys.Add(key);
        _resources.Add(resource);
        return key;
    }

    /// <summary>
    /// The resource's table key, <c>Type_xxxxx</c>. An inline resource keeps the key it was loaded or last saved with;
    /// a new one gets a key hashed from where it is first used (entity or resource, and property), so saving the same thing twice
    /// writes the same keys and adding a resource never renames the others. External references are keyed by their UID.
    /// </summary>
    private string NewKey(Resource resource)
    {
        if (resource.IsExternal)
            return UniqueKey(TypeNameOf(resource), resource.Uid ?? resource.ResourcePath!);
        if (resource.SceneLocalId is { Length: > 0 } kept && !_usedKeys.Contains(kept))
            return kept;
        var key = UniqueKey(TypeNameOf(resource), $"{_siteOwner}:{_siteMember}");
        resource.SceneLocalId = key;
        return key;
    }

    private string UniqueKey(string typeName, string seed) => KeyFor(typeName, seed, _usedKeys.Contains);

    /// <summary>A key for a new resource that no other has.</summary>
    internal static string KeyFor(string typeName, string seed, Predicate<string> isUsed)
    {
        for (var attempt = 0; ; attempt++)
        {
            var key = $"{typeName}_{Hash5(attempt == 0 ? seed : $"{seed}#{attempt}")}";
            if (!isUsed(key))
                return key;
        }
    }

    private static string TypeNameOf(Resource resource) => resource is MissingResource missing
        ? missing.OriginalType
        : TypeRegistry.Get(resource.GetType())?.Name ?? resource.GetType().Name;

    // Five base-36 digits (60 million values) of a 64-bit FNV-1a hash: short, and collisions within a file are retried.
    private static string Hash5(string seed)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(seed))
            hash = (hash ^ b) * 1099511628211UL;

        Span<char> digits = stackalloc char[5];
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            digits[i] = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(hash % 36)];
            hash /= 36;
        }

        return new string(digits);
    }

    /// <summary>Serializes <paramref name="resource"/> as a standalone resource file.</summary>
    public byte[] WriteResource(Resource resource, string uid)
    {
        ArgumentNullException.ThrowIfNull(resource);
        // The resource itself is the file, not a table entry; its sub-resources go in the table.
        using (var sink = new Utf8JsonWriter(Stream.Null, DiscoveryOptions))
        {
            _siteOwner = string.Empty;
            sink.WriteStartObject();
            WriteTypeAndProps(sink, resource);
            sink.WriteEndObject();
            for (var i = 0; i < _resources.Count; i++)
                WriteResourceEntry(sink, _resources[i]);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, SceneFormat.CompactWriteOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("format", SceneFormat.Current);
            w.WriteString("uid", uid);
            WriteTypeAndProps(w, resource, WriteResourceTable);
            w.WriteEndObject();
        }

        return SceneJsonLayout.Format(buffer.WrittenSpan);
    }

    private void WriteResourceTable(Utf8JsonWriter w)
    {
        if (_resources.Count == 0)
            return;
        w.WriteStartObject("resources");
        for (var i = 0; i < _resources.Count; i++)
        {
            w.WritePropertyName(_keys[_resources[i]]);
            WriteResourceEntry(w, _resources[i]);
        }

        w.WriteEndObject();
    }

    private void WriteResourceEntry(Utf8JsonWriter w, Resource resource)
    {
        _siteOwner = _keys[resource];
        w.WriteStartObject();
        if (resource.IsExternal)
        {
            if (resource.Uid is not null)
                w.WriteString("ref", resource.Uid);
            w.WriteString("path", _assets.ToProjectPath(resource.ResourcePath!));
        }
        else
        {
            WriteTypeAndProps(w, resource);
        }

        w.WriteEndObject();
    }

    private void WriteTypeAndProps(Utf8JsonWriter w, Resource resource, Action<Utf8JsonWriter>? between = null)
    {
        if (resource is MissingResource missing)
        {
            w.WriteString("type", missing.OriginalType);
            if (missing.Version != 1)
                w.WriteNumber("v", missing.Version);
            between?.Invoke(w);
            if (missing.RawProperties.ValueKind == JsonValueKind.Object)
            {
                w.WritePropertyName("props");
                _siteMember = "props";
                RawProperties.Write(w, missing.RawProperties, missing.ResourceReferences, this);
            }
        }
        else
        {
            var info = InfoFor(resource);
            w.WriteString("type", info.Name);
            if (info.Version != 1)
                w.WriteNumber("v", info.Version);
            between?.Invoke(w);
            WriteProps(w, resource, info, info.DefaultInstance, "props");
        }
    }

    private void WriteProps(Utf8JsonWriter w, object target, ResourceTypeInfo info, object? reference, string propertyName)
    {
        var started = false;
        foreach (var property in info.Properties)
        {
            if (reference is not null && property.ValueEquals(target, reference))
                continue;
            if (!started)
            {
                w.WriteStartObject(propertyName);
                started = true;
            }

            w.WritePropertyName(property.Name);
            _siteMember = property.Name;
            property.Write(w, target, this);
        }

        if (started)
            w.WriteEndObject();
    }

    private static ResourceTypeInfo InfoFor(object value) =>
        TypeRegistry.Get(value.GetType())
        ?? throw new InvalidOperationException(
            $"{value.GetType().FullName} is not registered, so it cannot be saved. Reference MainframeEngine.Generators " +
            "as an analyzer in its project and make the type public or internal.");
}
