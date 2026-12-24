using System.Text.RegularExpressions;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>
/// ADR 0249: every engine file extension starts with <c>mf</c> (<see cref="FileExtensions"/>). Projects made before it
/// have <c>x.mscene</c>, <c>x.mres</c>, <c>x.png.meta</c> and the other names of <see cref="Names"/>.
/// <c>mfe upgrade</c> renames the files under <c>Assets/</c> and rewrites the scene, resource, music, song and
/// probe-data paths in the project's text files. References by UID survive as they are; sidecars are never named in
/// content. (The editor's <c>FileExtensionMigration</c>, moved here by issue #425.)
/// </summary>
internal static partial class LegacyFileNames
{
    /// <summary>The names before ADR 0249, each with the extension that replaced it.</summary>
    internal static readonly (string Legacy, string Current)[] Names =
    [
        (".mscene", FileExtensions.Scene),
        (".mres", FileExtensions.Resource),
        (".mmusic", FileExtensions.Music),
        (".msong", FileExtensions.Song),
        (".msave", FileExtensions.Save),
        (".meta", FileExtensions.Meta),
        (".probes", FileExtensions.LightProbes),
        (".spvlock", FileExtensions.ShaderLock),
        (".layout.json", FileExtensions.ShaderLayout),
    ];

    // Text files that can name a scene, resource, music, song or probe-data file. Other files are only renamed.
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        FileExtensions.Scene, FileExtensions.Resource, FileExtensions.Music, FileExtensions.Song, ".rml", ".rcss", ".json",
        ".po", ".pot", FileExtensions.Project, ".cs", ".csproj", ".props", ".targets",
    };

    /// <summary>True when a file with this name (after any rename) can hold a path to rewrite.</summary>
    public static bool IsTextFile(string fileName) => TextExtensions.Contains(Path.GetExtension(fileName));

    /// <summary>
    /// <paramref name="text"/> with every <c>.mscene</c>, <c>.mres</c>, <c>.mmusic</c>, <c>.msong</c> and <c>.probes</c>
    /// file name moved to its current extension (not <c>.mresults</c> or <c>x.probes2</c>). In C# (<paramref name="code"/>)
    /// only a name that ends a string literal moves, so a member access such as <c>volume.probes</c> stays.
    /// </summary>
    public static string Rewrite(string text, bool code = false) => (code ? ReferencedInCode() : ReferencedExtension()).Replace(text, static m => m.Value switch
    {
        ".mscene" => FileExtensions.Scene,
        ".mres" => FileExtensions.Resource,
        ".mmusic" => FileExtensions.Music,
        ".msong" => FileExtensions.Song,
        _ => FileExtensions.LightProbes,
    });

    /// <summary>The file's name after the rename, or null when it has no legacy extension.</summary>
    public static string? UpgradedName(string fileName)
    {
        foreach (var (legacy, current) in Names)
        {
            if (!fileName.EndsWith(legacy, StringComparison.OrdinalIgnoreCase))
                continue;
            // A shader's layout and lock only next to the shader (not any settings.layout.json).
            if ((current == FileExtensions.ShaderLayout || current == FileExtensions.ShaderLock)
                && !fileName.EndsWith(".slang" + legacy, StringComparison.OrdinalIgnoreCase))
                return null;
            return string.Concat(fileName.AsSpan(0, fileName.Length - legacy.Length), current);
        }

        return null;
    }

    // ".mscene", "x.mres\"", "x.probes" — not ".mresults" or "x.probes2".
    [GeneratedRegex(@"\.(mscene|mres|mmusic|msong|probes)(?![A-Za-z0-9_])")]
    private static partial Regex ReferencedExtension();

    [GeneratedRegex(@"\.(mscene|mres|mmusic|msong|probes)(?="")")]
    private static partial Regex ReferencedInCode();
}
