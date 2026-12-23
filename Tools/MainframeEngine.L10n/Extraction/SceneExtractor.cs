using System.Text.Json;

namespace MainframeEngine.L10n.Extraction;

/// <summary>
/// Extracts <c>[Export(Translatable = true)]</c> string values from scene (<c>.mfscene</c>) and resource (<c>.mfres</c>)
/// files: node properties, components of entities, nested-instance properties and overrides (typed through the instanced scene file), and
/// inline resources. Each reference carries the JSON line of the value; the extracted comment names the node path and
/// property for translators.
/// </summary>
internal sealed class SceneExtractor(TranslatablePropertyIndex index, string projectRoot)
{
    private const int MaxInstanceDepth = 16;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Dictionary<string, Dictionary<string, string>?> _instanceTypes = new(StringComparer.Ordinal);
    private string _currentFile = string.Empty;

    /// <summary>File extensions scanned in directories (with their names before ADR 0249, for projects not migrated yet).</summary>
#pragma warning disable MF2009 // the extractor still reads a project whose files `mfe upgrade` has not renamed yet
    public static readonly string[] Extensions =
        [FileExtensions.Scene, FileExtensions.Resource, FileExtensions.LegacyOf(FileExtensions.Scene)!, FileExtensions.LegacyOf(FileExtensions.Resource)!];
#pragma warning restore MF2009

    /// <summary>Node or resource types found in files that the index does not know (pass <c>--assembly</c>).</summary>
    public SortedSet<string> UnknownTypes { get; } = new(StringComparer.Ordinal);

    /// <summary>Adds the translatable values of one file; returns how many were added.</summary>
    public int Extract(string file, string reference, TemplateBuilder builder)
    {
        _currentFile = Path.GetFullPath(file);
        var bytes = File.ReadAllBytes(file);
        var lines = JsonLineIndex.Build(bytes);
        using var document = JsonDocument.Parse(bytes, JsonOptions);
        var root = document.RootElement;
        var context = new FileContext(reference, lines, builder);

        if (root.TryGetProperty("resources", out var resources) && resources.ValueKind == JsonValueKind.Object)
        {
            foreach (var resource in resources.EnumerateObject())
                ExtractResource(context, resource.Value, $"resources/{resource.Name}", $"resource {resource.Name}");
        }

        if (root.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
            ExtractNodeList(context, nodes);
        else if (root.TryGetProperty("entities", out var entities) && entities.ValueKind == JsonValueKind.Array)
            ExtractEntities(context, entities);
        else if (root.TryGetProperty("root", out var node) && node.ValueKind == JsonValueKind.Object)
            ExtractNode(context, node, "root", parentPath: null); // format 1: children nested
        else if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
            ExtractProps(context, type.GetString()!, root, "", Path.GetFileName(file)); // a .mfres file

        return context.Added;
    }

    private void ExtractResource(FileContext context, JsonElement resource, string jsonPath, string label)
    {
        if (resource.ValueKind == JsonValueKind.Object && resource.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
            ExtractProps(context, type.GetString()!, resource, jsonPath, label);
    }

    // Format 3: the components of each entity, and what a scene that stands in this one has different.
    private void ExtractEntities(FileContext context, JsonElement entities)
    {
        var i = 0;
        foreach (var entity in entities.EnumerateArray())
        {
            var name = entity.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : $"{i}";
            if (entity.TryGetProperty("components", out var components))
                ExtractComponents(context, components, $"entities/{i}/components", name);
            if (entity.TryGetProperty("overrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object)
            {
                foreach (var target in overrides.EnumerateObject())
                    ExtractComponents(context, target.Value, $"entities/{i}/overrides/{target.Name}", $"{name}/{target.Name}");
            }

            i++;
        }
    }

    private void ExtractComponents(FileContext context, JsonElement components, string jsonPath, string entity)
    {
        if (components.ValueKind != JsonValueKind.Object)
            return;
        foreach (var component in components.EnumerateObject())
        {
            if (component.Value.ValueKind == JsonValueKind.Object)
                ExtractValues(context, component.Name, component.Value, $"{jsonPath}/{component.Name}", $"entity {entity}");
        }
    }

    // Format 2: the root first, then every node with its "parent" path from the root.
    private void ExtractNodeList(FileContext context, JsonElement nodes)
    {
        var rootName = "?";
        var i = 0;
        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                var name = NameOf(node);
                var parent = node.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : null;
                if (i == 0)
                    rootName = name;
                var nodePath = i == 0 ? name : parent is null or "." ? $"{rootName}/{name}" : $"{rootName}/{parent}/{name}";
                ExtractEntry(context, node, $"nodes/{i}", nodePath);
            }

            i++;
        }
    }

    private static string NameOf(JsonElement node) =>
        node.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "?";

    private void ExtractNode(FileContext context, JsonElement node, string jsonPath, string? parentPath)
    {
        var name = NameOf(node);
        var nodePath = parentPath is null ? name : $"{parentPath}/{name}";
        ExtractEntry(context, node, jsonPath, nodePath);

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var child in children.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.Object)
                    ExtractNode(context, child, $"{jsonPath}/children/{i}", nodePath);
                i++;
            }
        }
    }

    // One node's own values: its properties, or an instance's root properties and overrides.
    private void ExtractEntry(FileContext context, JsonElement node, string jsonPath, string nodePath)
    {
        if (node.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
        {
            ExtractProps(context, type.GetString()!, node, jsonPath, $"node {nodePath}");
        }
        else if (node.TryGetProperty("instance", out _))
        {
            var types = node.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
                ? InstanceTypes(p.GetString()!, _currentFile, depth: 0)
                : null;
            if (types is null)
            {
                UnknownTypes.Add($"(instance of {(p.ValueKind == JsonValueKind.String ? p.GetString() : "unknown scene")})");
            }
            else
            {
                if (types.TryGetValue(".", out var rootType))
                    ExtractProps(context, rootType, node, jsonPath, $"node {nodePath}");
                if (node.TryGetProperty("overrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object)
                {
                    foreach (var target in overrides.EnumerateObject())
                    {
                        if (types.TryGetValue(target.Name, out var targetType))
                            ExtractValues(context, targetType, target.Value, $"{jsonPath}/overrides/{target.Name}", $"node {nodePath}/{target.Name}");
                        else
                            UnknownTypes.Add($"(override target {target.Name})");
                    }
                }
            }
        }
    }

    private void ExtractProps(FileContext context, string type, JsonElement owner, string jsonPath, string label)
    {
        if (!owner.TryGetProperty("props", out var props) || props.ValueKind != JsonValueKind.Object)
            return;
        ExtractValues(context, type, props, $"{jsonPath}/props".TrimStart('/'), label);
    }

    private void ExtractValues(FileContext context, string type, JsonElement props, string jsonPath, string label)
    {
        if (!index.IsKnown(type))
        {
            UnknownTypes.Add(type);
            return;
        }

        foreach (var property in props.EnumerateObject())
        {
            if (!index.IsTranslatable(type, property.Name))
                continue;
            var valuePath = $"{jsonPath}/{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                context.Add(property.Value.GetString()!, valuePath, $"{label} ({type}.{property.Name})");
            }
            else if (property.Value.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        context.Add(item.GetString()!, $"{valuePath}/{i}", $"{label} ({type}.{property.Name}[{i}])");
                    i++;
                }
            }
        }
    }

    /// <summary>
    /// Node path → type for the scene at <paramref name="scenePath"/> (a content path such as
    /// <c>Assets/Scenes/Player.mfscene</c>), including nodes of scenes it instances, so instance properties and
    /// overrides can be typed. Null when the file cannot be found or read.
    /// </summary>
    private Dictionary<string, string>? InstanceTypes(string scenePath, string fromFile, int depth)
    {
        if (depth > MaxInstanceDepth || ResolveScene(scenePath, fromFile) is not { } file)
            return null;
        if (_instanceTypes.TryGetValue(file, out var cached))
            return cached;
        _instanceTypes[file] = null; // cycle guard

        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file), JsonOptions);
            if (document.RootElement.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
                CollectTypes(nodes, types, file, depth);
            else if (document.RootElement.TryGetProperty("root", out var root))
                CollectTypes(root, ".", types, file, depth);
        }
        catch (JsonException)
        {
            return null;
        }

        _instanceTypes[file] = types;
        return types;
    }

    /// <summary>
    /// The file for a scene path stored in a scene: relative to the project root, else to the folder that holds the
    /// referencing file's <c>Assets/</c> (any ancestor of it), so extraction works whatever <c>--root</c> is.
    /// </summary>
    private string? ResolveScene(string scenePath, string fromFile)
    {
        var candidate = Path.GetFullPath(Path.Combine(projectRoot, scenePath));
        if (File.Exists(candidate))
            return candidate;
        for (var directory = Path.GetDirectoryName(fromFile); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
        {
            candidate = Path.GetFullPath(Path.Combine(directory, scenePath));
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    // Format 2: paths come from each node's "parent" (relative to the root, "." for the root itself).
    private void CollectTypes(JsonElement nodes, Dictionary<string, string> types, string file, int depth)
    {
        var first = true;
        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object)
                continue;
            var parent = node.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : ".";
            var path = first ? "." : parent == "." ? NameOf(node) : $"{parent}/{NameOf(node)}";
            CollectEntryType(node, path, types, file, depth);
            first = false;
        }
    }

    // Format 1: children nested in their parents.
    private void CollectTypes(JsonElement node, string path, Dictionary<string, string> types, string file, int depth)
    {
        CollectEntryType(node, path, types, file, depth);

        if (!node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
            return;
        foreach (var child in children.EnumerateArray())
        {
            if (child.ValueKind != JsonValueKind.Object || !child.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
                continue;
            var parent = child.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : null;
            var basePath = parent is null or "." ? path : path == "." ? parent : $"{path}/{parent}";
            CollectTypes(child, basePath == "." ? name.GetString()! : $"{basePath}/{name.GetString()}", types, file, depth);
        }
    }

    // The node's type at path, or the types of an instanced scene's nodes under path.
    private void CollectEntryType(JsonElement node, string path, Dictionary<string, string> types, string file, int depth)
    {
        if (node.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
        {
            types[path] = type.GetString()!;
        }
        else if (node.TryGetProperty("path", out var scene) && scene.ValueKind == JsonValueKind.String
                 && InstanceTypes(scene.GetString()!, file, depth + 1) is { } inner)
        {
            foreach (var (innerPath, innerType) in inner)
                types[innerPath == "." ? path : path == "." ? innerPath : $"{path}/{innerPath}"] = innerType;
        }
    }

    private sealed class FileContext(string reference, JsonLineIndex lines, TemplateBuilder builder)
    {
        public int Added { get; private set; }

        public void Add(string text, string jsonPath, string comment)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var line = lines.LineOf(jsonPath);
            builder.Add(null, text, null, line > 0 ? $"{reference}:{line}" : reference, comment);
            Added++;
        }
    }
}

/// <summary>Line numbers of string values in a JSON file, by slash-separated path (<c>root/children/0/props/Title</c>).</summary>
internal sealed class JsonLineIndex
{
    private readonly Dictionary<string, int> _lines = new(StringComparer.Ordinal);

    public int LineOf(string path) => _lines.GetValueOrDefault(path);

    public static JsonLineIndex Build(byte[] utf8)
    {
        var index = new JsonLineIndex();
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        // Each frame: the path of the container, and the next array index (-1 for objects).
        var stack = new Stack<(string Path, int NextIndex)>();
        string? property = null;
        var line = 1;
        long scanned = 0;

        string ValuePath()
        {
            if (stack.Count == 0)
                return string.Empty;
            var (path, next) = stack.Pop();
            string segment;
            if (next >= 0)
            {
                segment = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
                stack.Push((path, next + 1));
            }
            else
            {
                segment = property ?? string.Empty;
                stack.Push((path, next));
            }

            return path.Length == 0 ? segment : $"{path}/{segment}";
        }

        while (reader.Read())
        {
            var start = reader.TokenStartIndex;
            for (; scanned < start; scanned++)
            {
                if (utf8[scanned] == (byte)'\n')
                    line++;
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    property = reader.GetString();
                    break;
                case JsonTokenType.StartObject:
                    stack.Push((stack.Count == 0 ? string.Empty : ValuePath(), -1));
                    break;
                case JsonTokenType.StartArray:
                    stack.Push((ValuePath(), 0));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    stack.Pop();
                    break;
                case JsonTokenType.String:
                    index._lines[ValuePath()] = line;
                    break;
                default:
                    if (stack.Count > 0)
                        ValuePath(); // numbers, booleans, null: advance array indices
                    break;
            }
        }

        return index;
    }
}
