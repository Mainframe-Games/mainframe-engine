using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// One step of a file kind's upgrade: rewrites a version-<see cref="FromVersion"/> document into version <see cref="ToVersion"/> by
/// editing the JSON tree. Steps are static and use no reflection (trim- and NativeAOT-safe).
/// </summary>
public interface IFileUpgrader
{
    /// <summary>The <see cref="FileFormat.Name"/> this step belongs to.</summary>
    string Kind { get; }

    int FromVersion { get; }

    int ToVersion { get; }

    void Upgrade(JsonObject root);
}

/// <summary>An <see cref="IFileUpgrader"/> over a static lambda, one version at a time.</summary>
public sealed class FileUpgrader(string kind, int from, Action<JsonObject> upgrade) : IFileUpgrader
{
    private readonly Action<JsonObject> _upgrade = upgrade ?? throw new ArgumentNullException(nameof(upgrade));

    public string Kind { get; } = kind ?? throw new ArgumentNullException(nameof(kind));

    public int FromVersion { get; } = from;

    public int ToVersion => FromVersion + 1;

    public void Upgrade(JsonObject root) => _upgrade(root);
}

/// <summary>How a tool lays out a file kind's JSON when it rewrites it.</summary>
public enum FileLayout
{
    /// <summary>Two-space indent, one member per line (<c>project.mfproj</c>, <c>.mfmeta</c>).</summary>
    Indented,

    /// <summary>The scene layout (<see cref="SceneFormat.FormatJson"/>): short arrays and references on one line.</summary>
    Scene,
}

/// <summary>One versioned file kind of <see cref="FileFormats"/>.</summary>
public sealed class FileFormat
{
    internal FileFormat(string name, string suffix, int current, IReadOnlyList<IFileUpgrader> steps)
    {
        Name = name;
        Suffix = suffix;
        Current = current;
        Steps = steps;
    }

    /// <summary>The kind's name: <c>project</c>, <c>scene</c>, <c>resource</c>, <c>meta</c>, <c>settings</c>, <c>save</c>.</summary>
    public string Name { get; }

    /// <summary>What a file of this kind ends with: an extension (<c>.mfscene</c>) or a whole file name (<c>project.mfproj</c>).</summary>
    public string Suffix { get; }

    /// <summary>The version this engine writes. Bump it together with a step and a fixture (<c>FileFormatFixtureTests</c>).</summary>
    public int Current { get; }

    /// <summary>The top-level key that holds the version.</summary>
    public string VersionKey { get; init; } = "format";

    /// <summary>The version of a file without the <see cref="VersionKey"/>.</summary>
    public int VersionWhenMissing { get; init; } = 1;

    /// <summary>The steps from version 1 to <see cref="Current"/>, one per version.</summary>
    public IReadOnlyList<IFileUpgrader> Steps { get; }

    /// <summary>
    /// False for the player's own files (<c>settings.json</c>, <c>.mfsave</c>): the game upgrades them when it reads them
    /// on the player's machine, and no tool rewrites them.
    /// </summary>
    public bool ToolUpgrades { get; init; } = true;

    public FileLayout Layout { get; init; } = FileLayout.Indented;

    /// <summary>True when the engine's writer ends the file with a newline (<c>project.mfproj</c>).</summary>
    public bool FinalNewline { get; init; }

    /// <summary>True for scene and resource files, whose entries also carry per-type versions (<c>"v"</c>).</summary>
    public bool HasTypeVersions { get; init; }
}

/// <summary>A per-type upgrade <see cref="FileFormats.UpgradeTypes"/> did or could not do.</summary>
/// <param name="Type">The serialized type name.</param>
/// <param name="From">The version the entry had.</param>
/// <param name="To">The version it has now (equal to <paramref name="From"/> when it was left alone).</param>
/// <param name="Problem">Why the entry was left alone; null when it was upgraded.</param>
public readonly record struct TypeUpgrade(string Type, int From, int To, string? Problem);

/// <summary>
/// The table of every versioned file kind (issue #425, docs/upgrade/2.0/files.md): its name, current version, where the
/// version is read and the steps that upgrade an old file. <c>mfe upgrade</c> rewrites a project's files with it; the
/// loaders read old files with the same steps (<c>project.mfproj</c>) or with a read path that
/// <c>FileFormatFixtureTests</c> holds equal to them (scenes, sidecars).
/// </summary>
public static class FileFormats
{
    /// <summary><c>project.mfproj</c>; the steps are <see cref="ProjectSettingsFormat.Migrations"/>.</summary>
    public static FileFormat Project { get; } = new("project", ProjectSettings.FileName, ProjectSettingsFormat.Current, ProjectSteps()) { FinalNewline = true };

    /// <summary><c>.mfscene</c>. A file without <c>"format"</c> is read as current.</summary>
    public static FileFormat Scene { get; } = new("scene", FileExtensions.Scene, SceneFormat.Current, [new FileUpgrader("scene", 1, FlattenScene)])
    {
        VersionWhenMissing = SceneFormat.Current,
        Layout = FileLayout.Scene,
        HasTypeVersions = true,
    };

    /// <summary><c>.mfres</c>. Format 1 differs from 2 only in its numbered resource keys, which stay valid.</summary>
    public static FileFormat Resource { get; } = new("resource", FileExtensions.Resource, SceneFormat.Current, [new FileUpgrader("resource", 1, static _ => { })])
    {
        VersionWhenMissing = SceneFormat.Current,
        Layout = FileLayout.Scene,
        HasTypeVersions = true,
    };

    /// <summary><c>.mfmeta</c> sidecars.</summary>
    public static FileFormat Meta { get; } = new("meta", FileExtensions.Meta, AssetMeta.CurrentFormat, [new FileUpgrader("meta", 1, KeepLegacyShading)]);

    /// <summary><c>settings.json</c>, the player's settings (<see cref="ConfigFile"/>); never rewritten by a tool.</summary>
    public static FileFormat Settings { get; } = new("settings", UserSettings.FileName, ConfigFile.CurrentFormat, []) { ToolUpgrades = false };

    /// <summary><c>.mfsave</c> save games (<c>SaveSchema</c> migrations); never rewritten by a tool.</summary>
    public static FileFormat Save { get; } = new("save", FileExtensions.Save, SaveFile.CurrentFormat, []) { ToolUpgrades = false };

    /// <summary>Every kind.</summary>
    public static IReadOnlyList<FileFormat> All { get; } = [Project, Scene, Resource, Meta, Settings, Save];

    /// <summary>The kind of the file at <paramref name="path"/> (by its name), or null.</summary>
    public static FileFormat? ForPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = Path.GetFileName(path);
        foreach (var format in All)
        {
            var wholeName = !format.Suffix.StartsWith('.');
            if (wholeName ? name.Equals(format.Suffix, StringComparison.OrdinalIgnoreCase) : name.EndsWith(format.Suffix, StringComparison.OrdinalIgnoreCase))
                return format;
        }

        return null;
    }

    /// <summary>
    /// The version of <paramref name="root"/>. Throws <see cref="InvalidDataException"/> for a version newer than
    /// <see cref="FileFormat.Current"/> (no tool may touch a file a newer engine wrote) or below 1.
    /// </summary>
    public static int ReadVersion(FileFormat format, JsonObject root, string source)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(root);
        if (!root.ContainsKey(format.VersionKey))
            return format.VersionWhenMissing;
        if (format == Scene && root[format.VersionKey] is JsonValue version && version.TryGetValue(out int number) && number == EntityScene.Format)
            return format.Current; // a scene of entities: another kind of content, up to date as it is
        return JsonMigrations.ReadVersion(root, format.VersionKey, format.Current, source, $"{format.Name} format");
    }

    /// <summary>
    /// Runs the steps from the file's version to <see cref="FileFormat.Current"/> on <paramref name="root"/> and writes
    /// the version back. Returns false, with <paramref name="root"/> untouched, when the file is current.
    /// </summary>
    public static bool Upgrade(FileFormat format, JsonObject root, string source)
    {
        var version = ReadVersion(format, root, source);
        if (version >= format.Current)
            return false;

        for (; version < format.Current; version++)
            FindStep(format, version, source).Upgrade(root);

        if (root.ContainsKey(format.VersionKey))
        {
            root[format.VersionKey] = format.Current;
        }
        else
        {
            // A file from before the key existed: the version goes first, as every writer puts it.
            var members = root.ToArray();
            root.Clear();
            root[format.VersionKey] = format.Current;
            foreach (var (key, value) in members)
                root[key] = value;
        }

        return true;
    }

    /// <summary>
    /// Runs the <c>[SerializedMigration]</c> steps of every entry of a scene or resource file whose type is registered
    /// (<see cref="TypeRegistry"/>) and older than the type. Entries of unregistered types (a game's own, when its
    /// assembly is not loaded) are left as they are: the loader upgrades them when the game reads the file. Returns
    /// whether <paramref name="root"/> changed.
    /// </summary>
    public static bool UpgradeTypes(JsonObject root, ICollection<TypeUpgrade>? log = null) => UpgradeTypes(root, TypeRegistry.Get, log);

    /// <summary>As the other, with the types that <paramref name="types"/> knows: the upgrade tool has the node types of 1.x.</summary>
    internal static bool UpgradeTypes(JsonObject root, Func<string, ResourceTypeInfo?> types, ICollection<TypeUpgrade>? log)
    {
        ArgumentNullException.ThrowIfNull(root);
        var changed = false;
        if (root["nodes"] is JsonArray nodes)
        {
            foreach (var node in nodes)
                changed |= UpgradeEntry(node as JsonObject, types, log);
        }

        if (root["resources"] is JsonObject resources)
        {
            foreach (var (_, entry) in resources)
                changed |= UpgradeEntry(entry as JsonObject, types, log);
        }

        return UpgradeEntry(root, types, log) || changed; // a resource file is its own entry
    }

    /// <summary>The file's bytes in the kind's layout, as the engine's own writer of that kind lays it out.</summary>
    public static byte[] Write(FileFormat format, JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(root);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, format.Layout == FileLayout.Scene ? SceneFormat.CompactWriteOptions : SceneFormat.WriteOptions))
            root.WriteTo(writer);
        if (format.Layout == FileLayout.Scene)
            return SceneFormat.FormatJson(buffer.WrittenSpan);

        if (format.FinalNewline)
            buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    private static IFileUpgrader FindStep(FileFormat format, int from, string source)
    {
        foreach (var step in format.Steps)
        {
            if (step.FromVersion == from)
                return step;
        }

        throw new InvalidDataException($"'{source}': no upgrade step from {format.Name} format {from} to {from + 1}.");
    }

    private static IFileUpgrader[] ProjectSteps()
    {
        var migrations = ProjectSettingsFormat.Migrations;
        var steps = new IFileUpgrader[migrations.Count];
        for (var i = 0; i < steps.Length; i++)
            steps[i] = new FileUpgrader("project", migrations[i].From, migrations[i].Upgrade);
        return steps;
    }

    // Scene 1 → 2: "root" with nested "children" becomes the flat "nodes" list, parents first, each node naming its
    // parent by path from the root. A child of an instance kept its place inside the instance in its own "parent"
    // (relative to the instance); that becomes part of the path.
    private static void FlattenScene(JsonObject root)
    {
        if (root["root"] is not JsonObject tree)
            return;

        var nodes = new JsonArray();
        var members = root.ToArray();
        root.Clear();
        foreach (var (key, value) in members)
        {
            if (key == "root")
                root["nodes"] = nodes;
            else
                root[key] = value;
        }

        AddNode(nodes, tree, parentPath: null, containerPath: ".");
    }

    private static void AddNode(JsonArray nodes, JsonObject node, string? parentPath, string containerPath)
    {
        var members = node.ToArray();
        node.Clear();
        var name = string.Empty;
        string? inner = null;
        JsonArray? children = null;
        var flat = new JsonObject();
        foreach (var (key, value) in members)
        {
            switch (key)
            {
                case "children":
                    children = value as JsonArray;
                    break;
                case "parent":
                    inner = (value as JsonValue)?.GetValue<string>();
                    break;
                default:
                    if (key == "name")
                        name = (value as JsonValue)?.GetValue<string>() ?? string.Empty;
                    flat[key] = value;
                    if (key == "name" && parentPath is not null)
                        flat["parent"] = string.Empty; // placeholder: keeps "parent" right after "name"
                    break;
            }
        }

        string path;
        if (parentPath is null)
        {
            path = ".";
        }
        else
        {
            var parent = inner is null or "." ? containerPath : Join(containerPath, inner);
            if (!flat.ContainsKey("name"))
                flat["name"] = name;
            flat["parent"] = parent;
            path = Join(parent, name);
        }

        nodes.Add((JsonNode)flat);
        if (children is null)
            return;
        foreach (var child in children.ToArray())
        {
            children.Remove(child);
            if (child is JsonObject c)
                AddNode(nodes, c, parentPath: path, containerPath: path);
        }
    }

    private static string Join(string parent, string name) => parent == "." ? name : $"{parent}/{name}";

    // Meta 1 → 2 (ADR 0255): models import PBR unless "shading" says otherwise. A sidecar from before formats kept the
    // Blinn-Phong default it was written under, so the step writes that default out.
    private static void KeepLegacyShading(JsonObject root)
    {
        if ((root["importer"] as JsonValue)?.GetValue<string>() != ModelImportSettings.ImporterName)
            return;
        if (root["settings"] is not JsonObject settings)
            root["settings"] = settings = new JsonObject();
        settings["shading"] ??= "blinnPhong";
    }

    private static bool UpgradeEntry(JsonObject? entry, Func<string, ResourceTypeInfo?> types, ICollection<TypeUpgrade>? log)
    {
        if (entry?["type"] is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var type) || types(type) is not { } info)
            return false;
        var version = entry["v"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : 1;
        if (version >= info.Version)
            return false;

        for (var from = version; from < info.Version; from++)
        {
            if (info.Migrations.Any(m => m.FromVersion == from))
                continue;
            log?.Add(new TypeUpgrade(type, version, version, $"{type} has no migration from v{from}"));
            return false;
        }

        using var props = JsonDocument.Parse(entry["props"] is JsonObject p ? p.ToJsonString() : "{}");
        var bag = new PropertyBag(props.RootElement) { TypeName = type };
        for (var from = version; from < info.Version; from++)
            info.Migrations.First(m => m.FromVersion == from).Migrate(bag);
        if (!string.Equals(bag.TypeName, type, StringComparison.Ordinal))
        {
            log?.Add(new TypeUpgrade(type, version, version, $"{type} becomes {bag.TypeName}; the loader replaces it"));
            return false;
        }

        var upgraded = new JsonObject();
        foreach (var (name, value) in bag.Entries)
            upgraded[name] = JsonNode.Parse(value.GetRawText());

        // "v" sits right after "type"; "props" keeps its place.
        var members = entry.ToArray();
        entry.Clear();
        foreach (var (key, value) in members)
        {
            if (key == "v")
                continue;
            entry[key] = key == "props" ? upgraded : value;
            if (key == "type")
                entry["v"] = info.Version;
        }

        if (!entry.ContainsKey("props") && upgraded.Count > 0)
            entry["props"] = upgraded;
        log?.Add(new TypeUpgrade(type, version, info.Version, null));
        return true;
    }
}
