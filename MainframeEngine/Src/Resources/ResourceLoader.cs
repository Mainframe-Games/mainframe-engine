using System.Text.Json;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// Loads <c>.mfscene</c> (<see cref="PackedScene"/>) and <c>.mfres</c> files by path or UID and caches them by
/// UID, so every user shares one instance (Godot's <c>ResourceLoader</c>). Each <see cref="Load{T}"/> adds a
/// reference; <see cref="Resource.Release"/> drops it and the last release evicts the resource.
/// </summary>
/// <remarks>
/// UIDs resolve through <see cref="AssetDatabase.Current"/>. Relative paths resolve against
/// <see cref="AssetDatabase.ProjectRoot"/> (the app folder for games). Loading is synchronous; the cache is
/// thread-safe.
/// </remarks>
public static partial class ResourceLoader
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Resource> Cache = new(StringComparer.Ordinal);

    [ThreadStatic]
    private static HashSet<string>? _loading;

    /// <summary>Loads (or returns the cached) resource at <paramref name="pathOrUid"/> and adds a reference.</summary>
    public static T Load<T>(string pathOrUid) where T : Resource
    {
        var resource = Load(pathOrUid);
        if (resource is T typed)
            return typed;
        if (typeof(T) == typeof(EntityScene) && resource is PackedScene { IsImported: true } model)
        {
            try
            {
                return (T)(Resource)model.Entities; // which is released through the model
            }
            catch
            {
                model.Release();
                throw;
            }
        }

        resource.Release();
        throw new InvalidCastException($"'{pathOrUid}' is a {resource.GetType().Name}, not a {typeof(T).Name}.");
    }

    /// <summary>Loads (or returns the cached) resource at <paramref name="pathOrUid"/> and adds a reference.</summary>
    public static Resource Load(string pathOrUid)
    {
        ArgumentException.ThrowIfNullOrEmpty(pathOrUid);
        return AssetUid.IsUid(pathOrUid) ? LoadReference(pathOrUid, null, pathOrUid) : LoadReference(null, pathOrUid, pathOrUid);
    }

    /// <summary>
    /// Starts loading <paramref name="pathOrUid"/> on a worker thread (Godot's <c>load_threaded_request</c>); poll the
    /// returned task's <see cref="ResourceLoadTask{T}.Status"/> and take <see cref="ResourceLoadTask{T}.Result"/> (which adds
    /// a reference, as <see cref="Load{T}"/> does) once it is loaded. The cache is thread-safe and shared with
    /// <see cref="Load{T}"/>.
    /// For a whole scene with a loading screen use <see cref="SceneTree.ChangeSceneToFileAsync"/> (ADR 0183).
    /// </summary>
    public static ResourceLoadTask<T> LoadThreaded<T>(string pathOrUid) where T : Resource
    {
        ArgumentException.ThrowIfNullOrEmpty(pathOrUid);
        return new ResourceLoadTask<T>(pathOrUid);
    }

    /// <summary>True if <paramref name="pathOrUid"/> resolves to an existing file.</summary>
    public static bool Exists(string pathOrUid)
    {
        ArgumentException.ThrowIfNullOrEmpty(pathOrUid);
        var assets = AssetDatabase.Current;
        var path = AssetUid.IsUid(pathOrUid) ? assets.GetPath(pathOrUid) : pathOrUid;
        return path is not null && (ContentFiles.Exists(assets.ToAbsolutePath(path)) || Texture2D.IsCookedSource(assets.ToAbsolutePath(path)));
    }

    /// <summary>Whether <paramref name="pathOrUid"/> is a scene of entities (<see cref="EntityScene"/>). False also when there is no such file.</summary>
    internal static bool IsEntityScene(string pathOrUid)
    {
        var assets = AssetDatabase.Current;
        if ((AssetUid.IsUid(pathOrUid) ? assets.GetPath(pathOrUid) : pathOrUid) is not { } path || !FileExtensions.Matches(path, SceneFormat.SceneExtension))
            return false;
        var fullPath = assets.ToAbsolutePath(path);
        return ContentFiles.Exists(fullPath) && EntityScene.IsEntityScene(ContentFiles.ReadAllBytes(fullPath));
    }

    /// <summary>True if the resource with <paramref name="uid"/> is cached.</summary>
    public static bool IsCached(string uid)
    {
        lock (Gate)
            return Cache.ContainsKey(uid);
    }

    /// <summary>Drops every cached resource (calling <see cref="Resource.OnUnloaded"/>), e.g. on engine shutdown.</summary>
    public static void ClearCache()
    {
        Resource[] all;
        lock (Gate)
        {
            all = [.. Cache.Values.Distinct(ReferenceEqualityComparer.Instance).Cast<Resource>()];
            Cache.Clear();
            Stamps.Clear();
        }

        foreach (var resource in all)
        {
            resource.ClearReferences();
            Unload(resource);
        }

        ModelImporter.ClearCache();
    }

    /// <summary>
    /// Forgets everything cached that refers to types from <paramref name="assembly"/> before a game assembly is
    /// unloaded: resources of its types (and resources whose inline sub-resources are of its types) are evicted and
    /// unloaded, and cached scenes drop inline-resource tables that hold its types. Free every node of the assembly's
    /// types first. Returns the number of evicted resources.
    /// </summary>
    public static int ReleaseTypesOf(System.Reflection.Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        List<Resource> evicted = [];
        List<PackedScene> scenes = [];
        lock (Gate)
        {
            foreach (var (key, resource) in Cache.ToArray())
            {
                if (resource is PackedScene scene)
                {
                    if (!scenes.Contains(scene))
                        scenes.Add(scene);
                    continue;
                }

                if (resource is not EntityScene && resource.GetType().Assembly != assembly && resource.Dependencies?.References(assembly) != true)
                    continue;
                Cache.Remove(key);
                if (!evicted.Contains(resource))
                    evicted.Add(resource);
            }
        }

        foreach (var resource in evicted)
        {
            resource.ClearReferences();
            Unload(resource);
        }

        foreach (var scene in scenes)
            scene.ForgetResourcesOf(assembly);
        return evicted.Count;
    }

    /// <summary>
    /// Re-reads every cached <see cref="PackedScene"/> from its file, so the next <see cref="PackedScene.Instantiate"/>
    /// uses what is on disk now (a running game reloading a scene the editor just saved). Live instances are unaffected.
    /// Returns how many scenes were refreshed; scenes whose file is gone or unreadable keep their content (logged).
    /// </summary>
    public static int RefreshCachedScenes()
    {
        PackedScene[] scenes;
        lock (Gate)
        {
            // Scenes of entities hold copies of the scenes in them, so they are all read again when they are next loaded.
            foreach (var (key, _) in Cache.Where(static pair => pair.Value is EntityScene).ToArray())
                Cache.Remove(key);
            scenes =
            [
                .. Cache.Values.OfType<PackedScene>()
                    .Where(s => s.ResourcePath?.EndsWith(SceneFormat.SceneExtension, StringComparison.OrdinalIgnoreCase) == true)
                    .Distinct(),
            ]; // imported models are PackedScenes too, but are not .mfscene files
        }

        var assets = AssetDatabase.Current;
        var refreshed = 0;
        foreach (var scene in scenes)
        {
            var fullPath = assets.ToAbsolutePath(scene.ResourcePath!);
            try
            {
                scene.SetContent(ContentFiles.ReadAllBytes(fullPath), assets.ToProjectPath(fullPath));
                refreshed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                Log.Warning($"[Resources] Could not refresh '{scene.ResourcePath}': {e.Message}");
            }
        }

        return refreshed;
    }

    /// <summary>
    /// Resolves a reference from a file: by UID first (the path is only a hint, so moved files still resolve),
    /// then by path.
    /// </summary>
    internal static Resource LoadReference(string? uid, string? pathHint, string referencedFrom)
    {
        var assets = AssetDatabase.Current;
        string? path = null;
        if (uid is not null)
        {
            lock (Gate)
            {
                if (Cache.TryGetValue(uid, out var cached))
                {
                    cached.AddReference();
                    return cached;
                }
            }

            path = assets.GetPath(uid);
            if (path is null && pathHint is not null && ContentFiles.Exists(assets.ToAbsolutePath(pathHint)))
            {
                Log.Warning($"[Resources] UID {uid} (from '{referencedFrom}') is not in the asset database; using path '{pathHint}'.");
                path = pathHint;
            }
        }

        path ??= pathHint ?? throw new FileNotFoundException($"'{referencedFrom}' references unknown asset {uid}.");
        var fullPath = assets.ToAbsolutePath(path);
        var pathKey = assets.ToProjectPath(fullPath);

        lock (Gate)
        {
            if (Cache.TryGetValue(pathKey, out var byPath))
            {
                byPath.AddReference();
                return byPath;
            }
        }

        _loading ??= new HashSet<string>(StringComparer.Ordinal);
        if (!_loading.Add(pathKey))
            throw new InvalidDataException($"'{pathKey}' references itself (directly or through other resources).");
        try
        {
            var resource = ReadFile(fullPath, pathKey);
            lock (Gate)
            {
                // Another thread may have loaded it meanwhile; keep the first.
                var key = resource.Uid ?? pathKey;
                if (Cache.TryGetValue(key, out var raced))
                {
                    raced.AddReference();
                    return raced;
                }

                Cache[key] = resource;
                if (resource.Uid is not null)
                    Cache[pathKey] = resource;
                resource.AddReference();
            }

            if (resource.Uid is not null)
                assets.Register(resource.Uid, pathKey);
            RememberStamp(pathKey, fullPath);
            return resource;
        }
        finally
        {
            _loading.Remove(pathKey);
        }
    }

    /// <summary>Puts a just-saved resource in the cache under its UID and path (holding no reference).</summary>
    internal static void Register(Resource resource)
    {
        lock (Gate)
        {
            if (resource.Uid is not null)
                Cache[resource.Uid] = resource;
            if (resource.ResourcePath is not null)
                Cache[AssetDatabase.Current.ToProjectPath(resource.ResourcePath)] = resource;
        }

        if (resource.ResourcePath is not null)
            RememberStamp(AssetDatabase.Current.ToProjectPath(resource.ResourcePath), AssetDatabase.Current.ToAbsolutePath(resource.ResourcePath));
    }

    /// <summary>The cached resource with <paramref name="uid"/> (no reference added), or null.</summary>
    internal static Resource? GetCached(string uid)
    {
        lock (Gate)
            return Cache.GetValueOrDefault(uid);
    }

    // The count changes and the last reference evicts under Gate, where Load adds references: a Release racing another
    // thread's Load can neither lose a reference nor evict a resource that Load has just handed out.
    internal static void Release(Resource resource)
    {
        if (resource is EntityScene { Model: { } model })
            resource = model; // it lives as long as the model does
        lock (Gate)
        {
            if (resource.DropReference() > 0)
                return;
            if (resource.Uid is not null && Cache.TryGetValue(resource.Uid, out var byUid) && ReferenceEquals(byUid, resource))
                Cache.Remove(resource.Uid);
            if (resource.ResourcePath is not null)
            {
                var key = AssetDatabase.Current.ToProjectPath(resource.ResourcePath);
                if (Cache.TryGetValue(key, out var byPath) && ReferenceEquals(byPath, resource))
                    Cache.Remove(key);
            }
        }

        Unload(resource);
    }

    private static void Unload(Resource resource)
    {
        if (resource.Unloaded)
            return;
        resource.Unloaded = true;
        resource.Dependencies?.ReleaseExternal();
        resource.Dependencies = null;
        resource.OnUnloaded();
    }

    private static Resource ReadFile(string fullPath, string pathKey)
    {
        if (!ContentFiles.Exists(fullPath) && !Texture2D.IsCookedSource(fullPath)) // an export's cooked texture (ADR 0301) loads without its source
            throw new FileNotFoundException($"Resource file not found: '{pathKey}'.", fullPath);

        if (AssetImporters.Find(fullPath) is { } importer)
            return AssetDatabase.IsSelfDescribing(fullPath) ? ImportSelfDescribing(importer, fullPath, pathKey) : Import(importer, fullPath, pathKey);

        var bytes = ContentFiles.ReadAllBytes(fullPath);
        if (FileExtensions.Matches(fullPath, SceneFormat.SceneExtension))
        {
            if (EntityScene.IsEntityScene(bytes))
            {
                var entities = new EntityScene { ResourcePath = pathKey };
                entities.SetContent(bytes, pathKey);
                return entities;
            }

            var scene = new PackedScene { ResourcePath = pathKey };
            scene.SetContent(bytes, pathKey);
            return scene;
        }

        if (FileExtensions.Matches(fullPath, SceneFormat.ResourceExtension))
            return ReadResourceFile(bytes, pathKey);

        throw new NotSupportedException($"No loader for '{pathKey}' (expected {SceneFormat.SceneExtension}, " +
                                        $"{SceneFormat.ResourceExtension} or an imported type: {string.Join(", ", AssetImporters.Extensions)}).");
    }

    // Images, models, ...: the importer for the extension, with the .mfmeta sidecar's UID and settings.
    private static Resource Import(IAssetImporter importer, string fullPath, string pathKey)
    {
        var meta = AssetDatabase.Current.ReadOrCreateMeta(fullPath, create: false);
        var resource = importer.Import(fullPath, pathKey, meta);
        resource.ResourcePath = pathKey;
        resource.Uid = meta is not null && AssetUid.IsUid(meta.Uid) ? meta.Uid : null;
        return resource;
    }

    // Generated files that carry their own UID (adaptive music, .mfmusic): the importer reads the file, the UID is the file's.
    private static Resource ImportSelfDescribing(IAssetImporter importer, string fullPath, string pathKey)
    {
        var resource = importer.Import(fullPath, pathKey, null);
        resource.ResourcePath = pathKey;
        var uid = AssetDatabase.ReadEmbeddedUid(fullPath);
        resource.Uid = AssetUid.IsUid(uid) ? uid : null;
        return resource;
    }

    private static Resource ReadResourceFile(byte[] bytes, string pathKey)
    {
        JsonElement root;
        using (var doc = JsonDocument.Parse(bytes, SceneFormat.ReadOptions))
            root = doc.RootElement.Clone();

        var format = root.TryGetProperty("format", out var f) ? f.GetInt32() : SceneFormat.Current;
        root = SceneFormat.UpgradeFile(root, format, pathKey);

        var typeName = root.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(typeName))
            throw new InvalidDataException($"'{pathKey}' has no \"type\".");
        var version = root.TryGetProperty("v", out var v) ? v.GetInt32() : 1;
        var props = root.TryGetProperty("props", out var p) ? p : default;

        var table = new ResourceTable(SceneDocument.ParseResourceTable(root, pathKey), pathKey, keepKeys: format >= 2);
        Resource resource;
        var info = TypeRegistry.Get(typeName);
        if (info is { IsResource: true, IsAbstract: false })
        {
            resource = (Resource)info.CreateInstance();
            PropertyApplier.Apply(resource, info, props, version, table, pathKey);
        }
        else
        {
            Log.Warning($"[Resources] '{pathKey}': unknown resource type '{typeName}'; kept as MissingResource.");
            resource = new MissingResource(typeName, version, props) { ResourceReferences = RawProperties.ResolveReferences(props, table) };
        }

        resource.ResourcePath = pathKey;
        resource.Uid = root.TryGetProperty("uid", out var uid) ? uid.GetString() : null;
        resource.Dependencies = table; // external sub-resources are released when this one unloads
        return resource;
    }
}
