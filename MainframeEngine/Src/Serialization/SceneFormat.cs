using System.Text.Json;

namespace MainframeEngine.Serialization;

/// <summary>File-level constants of <c>.mfscene</c> / <c>.mfres</c> files.</summary>
public static class SceneFormat
{
    /// <summary>
    /// Format number of resource files. Files with a higher number are rejected; older ones still load. Since format 2 inline
    /// resources are keyed by stable ids (<c>"StandardMaterial3D_k3x9a"</c>) instead of numbers. Scenes in this format or an older one hold
    /// the nodes of 1.x, which <c>mfe scene upgrade</c> converts; those of entities have <see cref="EntityScene.Format"/>.
    /// </summary>
    public const int Current = 2;

    public const string SceneExtension = FileExtensions.Scene;
    public const string ResourceExtension = FileExtensions.Resource;

    internal static JsonElement UpgradeFile(JsonElement root, int format, string source)
    {
        if (format > Current)
            throw new InvalidDataException($"'{source}' has format {format}; this engine reads up to {Current}. Update the engine.");
        if (format < 1)
            throw new InvalidDataException($"'{source}' has an invalid format number {format}.");
        return root; // formats 1 and 2 differ in the layout of scenes only
    }

    /// <summary>
    /// Lays out JSON in the scene file style: two-space indent, one member per line, short arrays of scalars on one
    /// line (<c>[0, 1.5, 0]</c>). Tools that rewrite scene or resource files use it to keep their diffs minimal.
    /// </summary>
    public static byte[] FormatJson(ReadOnlySpan<byte> json) => SceneJsonLayout.Format(json);

    internal static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // Scene and resource files are written compact, then laid out by SceneJsonLayout (its "\n" on every OS keeps a
    // save on Windows byte-identical to one on macOS/Linux).
    internal static readonly JsonWriterOptions CompactWriteOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Other committed JSON (project.mfproj): "\n" on every OS (the default is Environment.NewLine).
    internal static readonly JsonWriterOptions WriteOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static Dictionary<string, JsonElement> ParseResourceTable(JsonElement file, string source)
    {
        var table = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (!file.TryGetProperty("resources", out var resources))
            return table;
        if (resources.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"'{source}': \"resources\" must be an object.");
        foreach (var r in resources.EnumerateObject())
            table[r.Name] = r.Value;
        return table;
    }
}
