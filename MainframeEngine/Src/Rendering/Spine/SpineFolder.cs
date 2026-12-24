using Spine;

namespace MainframeEngine;

/// <summary>
/// An exported Spine folder: one <c>.atlas</c> (with its pages) and the skeleton, a binary <c>.skel</c> or a <c>.json</c>.
/// When both are there the <c>.skel</c> wins (smaller and faster to load; Spine's advice for shipping).
/// </summary>
public readonly struct SpineFolder(in string rootFolder)
{
    public readonly string Path = rootFolder;
    public readonly string Name = rootFolder.Split('/')[^1];
    public readonly string AtlasPath = Find(rootFolder, "*.atlas") ?? throw new FileNotFoundException($"Spine folder '{rootFolder}' has no .atlas.");

    /// <summary>The skeleton export: the folder's <c>.skel</c>, else its <c>.json</c>.</summary>
    public readonly string SkeletonPath = Find(rootFolder, "*.skel") ?? Find(rootFolder, "*.json")
        ?? throw new FileNotFoundException($"Spine folder '{rootFolder}' has no .skel or .json skeleton.");

    /// <summary>The folder's <c>.json</c> export, or empty when it only has a <c>.skel</c> (see <see cref="SkeletonPath"/>).</summary>
    public readonly string JsonPath = Find(rootFolder, "*.json") ?? string.Empty;

    /// <summary>True when <see cref="SkeletonPath"/> is a binary <c>.skel</c>.</summary>
    public bool IsBinary => SkeletonPath.EndsWith(".skel", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the skeleton data with the reader its format needs.</summary>
    public SkeletonData ReadSkeletonData(Atlas atlas) => SpineContent.ReadSkeletonData(SkeletonPath, atlas);

    // The first match by name, so a folder loads the same file on every OS.
    private static string? Find(string folder, string pattern)
    {
        var files = ContentFiles.EnumerateFiles(ContentPaths.Resolve(folder), pattern).ToArray();
        if (files.Length == 0)
            return null;
        Array.Sort(files, StringComparer.Ordinal);
        return files[0];
    }
}
