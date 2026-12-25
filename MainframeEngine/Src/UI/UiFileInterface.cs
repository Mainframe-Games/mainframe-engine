using System.Reflection;
using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// The UI file interface: <c>.rml</c>/<c>.rcss</c>/templates/fonts/images through <see cref="ContentPaths"/>, with
/// optional <b>source content directories</b> checked first. In development (a Debug <c>GameHost</c> run) the game points
/// one at its project's <c>Assets/</c> folder, so documents load straight from the files being edited and hot reload needs no rebuild.
/// </summary>
/// <remarks>
/// A path <c>Assets/UI/hud.rml</c> is looked up as <c>&lt;source&gt;/UI/hud.rml</c> in each source directory (in
/// order), then in the application's <c>Assets/</c>. Absolute paths are used as-is.
/// <para><b>Localization (M9):</b> every <c>.rml</c> file (documents and templates) is served through
/// <see cref="DocumentPreprocessor"/> — by default <see cref="Localization.ITextTranslator.PrepareDocument"/>, which
/// translates attributes and marks <c>no-tr</c> text — before RmlUi parses it.</para>
/// </remarks>
public sealed class UiFileInterface : RmlContentFileInterface
{
    private readonly List<string> _sourceDirectories = [];
    private readonly List<(string Folder, Assembly Assembly)> _embedded = [];

    /// <summary>
    /// Rewrites every <c>.rml</c> source before RmlUi parses it (the <see cref="UiServer"/> installs
    /// <see cref="Localization.ITextTranslator.PrepareDocument"/>); null serves files unchanged.
    /// </summary>
    public Func<string, string>? DocumentPreprocessor { get; set; }

    /// <summary>An in-memory document source after <see cref="DocumentPreprocessor"/> (what a file would be served as).</summary>
    public string PrepareDocument(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return DocumentPreprocessor is { } prepare ? prepare(source) : source;
    }

    /// <summary>
    /// Serves what is under <paramref name="folder"/> from the resources that <paramref name="assembly"/> embeds, whose logical names are the paths: the documents of
    /// developer tools, of which no build has a file. Again with the same folder does nothing.
    /// </summary>
    internal void AddEmbedded(string folder, Assembly assembly)
    {
        if (!_embedded.Exists(e => e.Folder == folder + "/"))
            _embedded.Add((folder + "/", assembly));
    }

    private Stream? OpenEmbedded(string path)
    {
        foreach (var (folder, assembly) in _embedded)
        {
            if (path.StartsWith(folder, StringComparison.Ordinal))
                return assembly.GetManifestResourceStream(path);
        }

        return null;
    }

    public override Stream? Open(string path)
    {
        var embedded = OpenEmbedded(path);
        if (DocumentPreprocessor is null || !path.EndsWith(".rml", StringComparison.OrdinalIgnoreCase))
            return embedded ?? base.Open(path);
        using var stream = embedded ?? base.Open(path);
        if (stream is null)
            return null;
        // Documents load once (and on reload or a locale change), never per frame.
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return new MemoryStream(Encoding.UTF8.GetBytes(PrepareDocument(reader.ReadToEnd())), writable: false);
    }

    /// <summary>Directories standing in for <c>Assets/</c>, checked before the application's copy.</summary>
    public IReadOnlyList<string> SourceDirectories => _sourceDirectories;

    public void AddSourceDirectory(string contentDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentDirectory);
        var full = Path.GetFullPath(contentDirectory);
        if (!_sourceDirectories.Contains(full, StringComparer.Ordinal))
            _sourceDirectories.Add(full);
    }

    public override string? ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (Path.IsPathRooted(path))
            return ContentFiles.Exists(path) ? path : null;

        var relative = ContentRelative(path);
        foreach (var directory in _sourceDirectories)
        {
            var candidate = Path.GetFullPath(Path.Combine(directory, relative));
            if (ContentFiles.Exists(candidate))
                return candidate;
        }

        return base.ResolvePath(path);
    }

    /// <summary>The directory for a content path (source directories first), or null.</summary>
    public string? ResolveDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Path.IsPathRooted(path))
            return ContentFiles.DirectoryExists(path) ? path : null;
        var relative = ContentRelative(path);
        foreach (var directory in _sourceDirectories)
        {
            var candidate = Path.GetFullPath(Path.Combine(directory, relative));
            if (ContentFiles.DirectoryExists(candidate))
                return candidate;
        }

        var resolved = ContentPaths.Resolve(path);
        return ContentFiles.DirectoryExists(resolved) ? resolved : null;
    }

    /// <summary><c>Assets/UI/x.rml</c> → <c>UI/x.rml</c>; other relative paths are already content-relative.</summary>
    internal static string ContentRelative(string path)
    {
        var p = ContentPaths.UpgradeLegacyPath(path).Replace('\\', '/');
        const string prefix = ContentPaths.FolderName + "/";
        return p.StartsWith(prefix, StringComparison.Ordinal) ? p[prefix.Length..] : p;
    }
}
