namespace MainframeEngine.Export;

/// <summary>
/// The engine's own content folders, as the build copies them next to a game's (<c>Assets/UI/loading</c>, …), baked from
/// <c>MainframeEngine/Assets</c> when this tool is built (<c>EngineContent.g.cs</c>).
/// </summary>
internal static partial class EngineContent
{
    // "Assets/UI/loading" → itself, compared ignoring case; every ancestor folder included. Built on first use: the
    // generated FileFolders lives in another file, so a field initializer here could run before it (a benign race).
    private static Dictionary<string, string>? _folderSet;

    private static Dictionary<string, string> FolderSet => _folderSet ??= BuildFolders();

    /// <summary>
    /// The folders under <paramref name="assets"/> (a game's <c>Assets/</c>) whose name differs from an engine folder's
    /// only by case, with that engine folder (#232): on a case-insensitive disk (macOS, Windows) the build merges the two
    /// and the pack keeps one spelling. Only the outermost folder of a clash is reported.
    /// </summary>
    public static IReadOnlyList<(string Game, string Engine)> CaseCollisions(string assets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assets);
        var collisions = new List<(string, string)>();
        if (!Directory.Exists(assets))
            return collisions;
        foreach (var directory in Directory.EnumerateDirectories(assets, "*", SearchOption.AllDirectories))
        {
            var game = ContentPaths.FolderName + "/" + Path.GetRelativePath(assets, directory).Replace('\\', '/');
            if (FolderSet.TryGetValue(game, out var engine) && !string.Equals(game, engine, StringComparison.Ordinal) &&
                string.Equals(Parent(game), Parent(engine), StringComparison.Ordinal))
                collisions.Add((game, engine));
        }

        collisions.Sort(static (a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return collisions;
    }

    private static string Parent(string path) => path[..path.LastIndexOf('/')];

    private static Dictionary<string, string> BuildFolders()
    {
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recursiveDir in FileFolders)
        {
            var folder = (ContentPaths.FolderName + "/" + recursiveDir.Replace('\\', '/')).TrimEnd('/');
            for (; folder.Contains('/'); folder = Parent(folder))
                folders.TryAdd(folder, folder);
        }

        return folders;
    }
}
