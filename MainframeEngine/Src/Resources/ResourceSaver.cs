using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// Saves resources as <c>.mfres</c> files. After saving, the resource is external: scenes reference it by UID
/// instead of embedding it.
/// </summary>
public static class ResourceSaver
{
    /// <summary>Writes <paramref name="resource"/> to <paramref name="path"/>; returns its UID.</summary>
    public static string Save(Resource resource, string path)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (resource is EntityScene entities)
            return entities.Save(path);

        var assets = AssetDatabase.Current;
        var fullPath = assets.ToAbsolutePath(path);
        var projectPath = assets.ToProjectPath(fullPath);
        var uid = resource.Uid ?? ExistingUid(fullPath, projectPath) ?? AssetUid.Generate(AssetUid.ResourcePrefix);

        // Write before marking the resource external, so it is written inline as itself, not as a reference.
        var json = new SceneWriter().WriteResource(resource, uid);
        WriteAtomically(fullPath, json);

        resource.ResourcePath = projectPath;
        resource.Uid = uid;
        assets.Register(uid, projectPath);
        ResourceLoader.Register(resource);
        return uid;
    }

    internal static string? ExistingUid(string fullPath, string projectPath) =>
        (File.Exists(fullPath) ? AssetDatabase.ReadEmbeddedUid(fullPath) : null) ?? AssetDatabase.Current.GetUid(projectPath); // disk-io: the file about to be saved

    internal static void WriteAtomically(string fullPath, byte[] bytes) => DurableFile.Write(fullPath, bytes);
}
