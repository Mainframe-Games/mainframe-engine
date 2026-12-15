using System.Text.Json;

namespace MainframeEngine.Export;

/// <summary>
/// The export's texture cook (ADR 0301, docs/design/game-export.md#texture-cook): every staged image whose
/// <c>.mfmeta</c> asks for <c>compression</c> gets its encoded chain written next to it as
/// <c>&lt;image&gt;.&lt;slot&gt;.ktx2</c> (<see cref="Texture2D.CookedFileName"/>), one per slot the project's scenes and
/// resources use it in, and the source image is removed from the stage (its <c>.mfmeta</c> stays) unless something other
/// than a material or terrain layer uses it (a sprite, a tile set, a particle: it keeps exact pixels). Players never encode.
/// Encoding goes through the per-machine <see cref="TextureCache"/>, keyed on the project's own source file, so an export
/// after a run of the game reads the chains instead of encoding them.
/// </summary>
public static class TextureCook
{
    private static readonly string[] Images = [".png", ".jpg", ".jpeg", ".tga", ".bmp"];

    /// <summary>Cooks the images under <paramref name="stage"/>'s <c>Assets/</c>; returns how many were cooked.</summary>
    /// <param name="stage">The staged game (its <c>Assets/</c> holds the content).</param>
    /// <param name="project">The project folder: images are encoded from (and cached by) their source there when present.</param>
    /// <param name="line">Progress and warning lines.</param>
    public static int Run(string stage, string? project, Action<string> line)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        ArgumentNullException.ThrowIfNull(line);
        var assets = Path.Combine(stage, ContentPaths.FolderName);
        if (!Directory.Exists(assets))
            return 0;

        var database = new AssetDatabase(stage);
        var wanted = new List<(string File, TextureImportSettings Settings)>();
        foreach (var file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
        {
            if (!Images.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) || database.ReadOrCreateMeta(file, create: false) is not { } meta)
                continue;
            var settings = TextureImportSettings.FromMeta(meta, Path.GetRelativePath(stage, file));
            if (settings.Compression != TextureCompressionMode.None)
                wanted.Add((file, settings));
        }

        if (wanted.Count == 0)
            return 0;
        if (!TextureCompression.IsAvailable)
        {
            line($"Texture cook skipped: block compression is unavailable here ({TextureCompression.Problem}); " +
                 $"{wanted.Count} image(s) ship as sources and encode on the player's machine.");
            return 0;
        }

        var usage = Usage(stage);
        var cooked = 0;
        foreach (var (file, settings) in wanted)
        {
            var path = ToProjectPath(stage, file);
            var slots = usage.TryGetValue(path, out var used) ? used : [DefaultSlot(settings.Compression)];
            var source = project is not null && File.Exists(Path.Combine(project, path)) ? Path.Combine(project, path) : file;
            var texture = Texture2D.FromFile(source, settings);
            var written = 0;
            foreach (var slot in slots.Where(s => s != TextureSlot.Canvas).Order())
            {
                if (TextureCompression.EncodeForSlot(texture, slot) is not { } levels)
                    continue;
                File.WriteAllBytes(Texture2D.CookedFileName(file, slot), Ktx2.Write(levels));
                written++;
            }

            if (written == 0)
            {
                line($"Texture cook: {path} asks for '{settings.Compression.ToString().ToLowerInvariant()}' but every use of it stays RGBA8 (sprites, tile sets, UI); it ships as is.");
                continue;
            }

            if (!slots.Contains(TextureSlot.Canvas))
                File.Delete(file);
            cooked++;
        }

        line($"Texture cook: {cooked} image(s) cooked to KTX2.");
        return cooked;
    }

    // A texture no scene or resource names (loaded by path in code): the slot its mode is for.
    private static TextureSlot DefaultSlot(TextureCompressionMode mode) => mode switch
    {
        TextureCompressionMode.Bc5 => TextureSlot.Normal,
        TextureCompressionMode.Bc4 => TextureSlot.Data,
        _ => TextureSlot.Albedo,
    };

    /// <summary>
    /// Project path (<c>Assets/…</c>) → the slots the staged scenes and resources use it in. On a material
    /// (<c>…Material3D</c>) or a <see cref="TerrainLayer"/>, a property whose name has "Normal" is the normal slot; albedo,
    /// emission and plain textures the albedo slot; ORM, roughness, metallic, occlusion, height and masks the data slot.
    /// Anything else that holds it (nodes, tile sets, other resources) is <see cref="TextureSlot.Canvas"/>: the source ships.
    /// </summary>
    internal static Dictionary<string, HashSet<TextureSlot>> Usage(string stage)
    {
        var usage = new Dictionary<string, HashSet<TextureSlot>>(StringComparer.Ordinal);
        var assets = Path.Combine(stage, ContentPaths.FolderName);
        foreach (var file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
        {
            if (!FileExtensions.Matches(Path.GetFileName(file), FileExtensions.Scene) && !FileExtensions.Matches(Path.GetFileName(file), FileExtensions.Resource))
                continue;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllBytes(file));
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                var paths = new Dictionary<string, string>(StringComparer.Ordinal);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("resources", out var resources)
                                                                           && resources.ValueKind == JsonValueKind.Object)
                    foreach (var resource in resources.EnumerateObject())
                        if (resource.Value.ValueKind == JsonValueKind.Object && resource.Value.TryGetProperty("path", out var p) && p.GetString() is { } path)
                            paths[resource.Name] = path;
                Walk(document.RootElement, null, null, paths, usage);
            }
        }

        return usage;
    }

    // owner: the type of the nearest enclosing node or resource object ({ "type": …, "props": … }).
    private static void Walk(JsonElement element, string? property, string? owner, Dictionary<string, string> paths, Dictionary<string, HashSet<TextureSlot>> usage)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
                    owner = type.GetString();
                if (property is not null && element.TryGetProperty("res", out var res) && res.ValueKind == JsonValueKind.String
                    && paths.TryGetValue(res.GetString()!, out var path))
                {
                    if (!usage.TryGetValue(path, out var slots))
                        usage[path] = slots = [];
                    slots.Add(IsMaterial(owner) ? SlotOf(property) : TextureSlot.Canvas);
                }

                foreach (var child in element.EnumerateObject())
                    Walk(child.Value, child.Name, owner, paths, usage);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    Walk(item, property, owner, paths, usage);
                break;
        }
    }

    private static bool IsMaterial(string? owner) =>
        owner is not null && (owner.EndsWith("Material3D", StringComparison.Ordinal) || owner == nameof(TerrainLayer));

    internal static TextureSlot SlotOf(string property)
    {
        if (property.Contains("Normal", StringComparison.OrdinalIgnoreCase))
            return TextureSlot.Normal;
        string[] data = ["Orm", "Rough", "Metal", "Occlusion", "Height", "Mask", "Flow"];
        return data.Any(d => property.Contains(d, StringComparison.OrdinalIgnoreCase)) ? TextureSlot.Data : TextureSlot.Albedo;
    }

    private static string ToProjectPath(string stage, string file) => Path.GetRelativePath(stage, file).Replace('\\', '/');
}
