using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.EditorLink;
using MainframeEngine.L10n.Gettext;
using MainframeEngine.Localization;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>What came of a changed file.</summary>
/// <param name="Path">Its path in the project.</param>
/// <param name="Effect">What changed in the game, or why nothing did.</param>
/// <param name="Failed">It could not be read; the game goes on with what it had.</param>
internal readonly record struct AssetReload(string Path, string Effect, bool Failed);

/// <summary>
/// Hot reload of the game's files (docs/assets/hot-reload.md, ADR 0441): it watches their source folders, copies what changed to where the running game reads it, as a build
/// does, and brings what the game loaded from it up to date. Files that nothing has loaded are only copied.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class AssetHotReload : IHotReload
{
    private const int MaxResults = 256;
    private static readonly string[] ModelFiles = [.. new ModelImporter().Extensions];

    private static readonly ConditionalWeakTable<SceneTree, AssetHotReload> s_running = [];

    private readonly SceneTree _tree;
    private readonly List<string> _sources = [];
    private readonly List<DebouncedFileWatcher> _watchers = [];
    private readonly ConcurrentQueue<string> _changed = new(); // from the watchers' threads
    private readonly SpawnedScenes _spawned;
    private readonly ShaderBuilds _shaders;
    private readonly MusicLink _music;
    private readonly List<AssetReload> _results = []; // since TakeResults
    private SceneEntities? _current;
    private byte[]? _currentFile; // the current scene's, as it was when it was loaded: the game may have changed the environment since

    public AssetHotReload(SceneTree tree, IReadOnlyList<string> sources)
        : this(tree, sources, watch: true)
    {
    }

    /// <summary>One that does not watch (tests): <see cref="Reload"/> and <see cref="ReloadAll"/> say when.</summary>
    internal AssetHotReload(SceneTree tree, IReadOnlyList<string> sources, bool watch)
    {
        _tree = tree;
        _spawned = new SpawnedScenes(tree);
        _music = new MusicLink(tree);
        foreach (var source in sources.Select(static folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))).Distinct(StringComparer.Ordinal))
        {
            _sources.Add(source);
            if (!watch)
                continue;
            DebouncedFileWatcher watcher;
            try
            {
                watcher = new DebouncedFileWatcher(source);
            }
            catch (IOException e)
            {
                Log.Warning($"[Assets] No hot reload of {source}: {e.Message}"); // Linux has a limit on watches
                continue;
            }

            watcher.Changed += paths =>
            {
                foreach (var path in paths)
                    _changed.Enqueue(path);
                _tree.Frames.Request(); // a game that draws on demand may be waiting
            };
            _watchers.Add(watcher);
        }

        s_running.AddOrUpdate(tree, this);
        _shaders = new ShaderBuilds(_sources, _tree.Frames.Request);
        if (_watchers.Count > 0)
            Log.Info($"[Assets] Hot reload watches {string.Join(", ", _watchers.Select(static watcher => watcher.Directory))}.");
    }

    /// <summary>That of a running game; null when its source folders are not known.</summary>
    public static AssetHotReload? Of(SceneTree tree) => s_running.TryGetValue(tree, out var running) ? running : null;

    /// <summary>The folder of the game's project; null when there is none.</summary>
    public string? ProjectFolder => _sources.Count > 0 ? Path.GetDirectoryName(_sources[0]) : null;

    /// <summary>The source of a file of the game (<c>Assets/...</c>), or null.</summary>
    public string? SourceOf(string project) => project.StartsWith(AssetDatabase.ContentFolder + "/", StringComparison.Ordinal)
        ? _sources.Select(folder => Path.Combine(folder, project[(AssetDatabase.ContentFolder.Length + 1)..])).FirstOrDefault(File.Exists)
        : null;

    /// <summary>Whether shaders are being compiled, which are reloaded when they are done.</summary>
    public bool IsBuilding => _shaders.IsBuilding;

    public void Update(double delta)
    {
        RememberScene();
        _music.Update(delta, null);
        if (_shaders.TryTake(out var built, out var failed))
            Reload(built, failed);
        if (_changed.IsEmpty || _tree.IsLoading || _tree.Studio is { IsOpen: true }) // which has the project's files as the current ones
            return;
        var paths = new List<string>();
        while (_changed.TryDequeue(out var path))
            paths.Add(path);
        Reload(paths);
    }

    /// <summary>Applies all files in the source folders that are not what the game reads.</summary>
    /// <returns>What came of them. Shaders come later, when they are built (<see cref="IsBuilding"/>).</returns>
    public List<AssetReload> ReloadAll() => Reload(_sources);

    /// <summary>What came of all files since this was last asked, also of those that the watchers noticed.</summary>
    public AssetReload[] TakeResults()
    {
        AssetReload[] results = [.. _results];
        _results.Clear();
        return results;
    }

    /// <summary>Applies files in the source folders, or all in some of these.</summary>
    /// <param name="paths">The files.</param>
    /// <param name="failed">What is known to have failed already.</param>
    public List<AssetReload> Reload(IEnumerable<string> paths, IEnumerable<(string Path, string Error)>? failed = null)
    {
        RenderLane.Join();
        RememberScene();
        RunSession.Current?.SkipAllocations(); // reading files allocates; the game did not
        var results = new List<AssetReload>();
        foreach (var (path, error) in failed ?? [])
            results.Add(new AssetReload(InProject(path)!, error, Failed: true));
        var files = new SortedSet<string>(StringComparer.Ordinal); // in the project
        foreach (var path in paths.SelectMany(FilesOf).Distinct(StringComparer.Ordinal))
        {
            if (InProject(path) is not { } project || IsIgnored(path, project))
                continue;
            try
            {
                if (Bring(path, project) is not { } brought)
                    continue;
                files.Add(brought);
                if (path.EndsWith(Shader.Extension, StringComparison.OrdinalIgnoreCase))
                    _shaders.Changed(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PoFormatException)
            {
                results.Add(new AssetReload(project, e.Message, Failed: true));
            }
        }

        Apply(files, results);
        foreach (var result in results)
        {
            if (result.Failed)
                Log.Warning($"[Assets] '{result.Path}' was not reloaded, the game keeps what it has: {result.Effect}"); // no error: a file saved half-way must not end the run
            else
                Log.Info($"[Assets] Reloaded '{result.Path}': {result.Effect}.");
            if (!result.Failed)
                RunSession.Current?.AddReload(result.Path);
        }

        _results.AddRange(results);
        if (_results.Count > MaxResults) // nobody asks
            _results.RemoveRange(0, _results.Count - MaxResults);
        return results;
    }

    public void Dispose()
    {
        if (Of(_tree) == this)
            s_running.Remove(_tree);
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _spawned.Dispose();
        _shaders.Dispose();
    }

    // A folder that was moved here is told as one change, and so is one of which the system lost track.
    private static IEnumerable<string> FilesOf(string path)
    {
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full))
            return Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories);
        return File.Exists(full) ? [full] : []; // one that was deleted stays with the running game
    }

    private string? InProject(string path) =>
        _sources.Find(folder => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)) is { } source
            ? $"{AssetDatabase.ContentFolder}/{Path.GetRelativePath(source, path).Replace('\\', '/')}"
            : null;

    private bool IsIgnored(string path, string project)
    {
        var name = Path.GetFileName(project);
        if (name.EndsWith(".mo", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.ChangeExtension(path, ".po")))
            return true; // builds take the .po as well
        if (UiHotReload.Classify(name) is UiReloadKind.Documents or UiReloadKind.StyleSheets && _tree.Servers.Get<UiServer>() is { HotReloadEnabled: true })
            return true; // the UI server of an engine built in Debug watches and reads the sources itself
        return name.StartsWith('.') || name.EndsWith('~') || name.EndsWith(".pot", StringComparison.OrdinalIgnoreCase) || AssetDatabase.IsTemporary(name)
            || AssetDatabase.IsInPartialFolder(project) || ContentPaths.IsEditorOnly(project);
    }

    // Puts a source file where the game reads it. Gives its path in the project, or null when the game has it already: what the editor or the game itself saved to both places,
    // and what a build copied.
    private static string? Bring(string source, string project)
    {
        var isCatalog = project.EndsWith(".po", StringComparison.OrdinalIgnoreCase);
        if (isCatalog)
            project = Path.ChangeExtension(project, ".mo");
        var target = AssetDatabase.Current.ToAbsolutePath(project);
        if (isCatalog)
        {
            var compiled = MoFormat.Write(PoParser.ParseFile(source));
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(compiled))
                return null;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, compiled);
            return project;
        }

        if (string.Equals(source, target, StringComparison.Ordinal))
            return project; // the game runs in its project folder
        if (IsSame(source, target))
            return null;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true); // with its time, so that the next build has nothing to copy
        return project;
    }

    private static bool IsSame(string source, string target)
    {
        var (a, b) = (new FileInfo(source), new FileInfo(target));
        return b.Exists && a.Length == b.Length && (a.LastWriteTimeUtc == b.LastWriteTimeUtc || File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)));
    }

    private void Apply(SortedSet<string> files, List<AssetReload> results)
    {
        var scenes = new HashSet<EntityScene>();
        var assets = new SortedSet<string>(StringComparer.Ordinal);
        var translations = new List<string>();
        foreach (var file in files)
        {
            if (FileExtensions.Matches(file, AssetDatabase.MetaExtension))
                assets.Add(file[..^AssetDatabase.MetaExtension.Length]);
            else if (file.EndsWith(".mo", StringComparison.OrdinalIgnoreCase))
                translations.Add(file);
            else if (file.EndsWith(Shader.Extension + SurfaceShaderBuild.LockExtension, StringComparison.OrdinalIgnoreCase))
                assets.Add(file[..^SurfaceShaderBuild.LockExtension.Length]); // written last: the shader was built
            else if (!AssetDatabase.IsBuildOutput(Path.GetFileName(file)) && !file.EndsWith(Shader.Extension, StringComparison.OrdinalIgnoreCase))
                assets.Add(file);
        }

        foreach (var file in assets)
        {
            Register(file);
            ApplyOne(file, scenes, results);
        }

        if (scenes.Count > 0)
            ReloadScenes(scenes, results);
        if (translations.Count == 0)
            return;
        Tr.Reload();
        foreach (var file in translations)
            results.Add(new AssetReload(file, "the translations were read again", Failed: false));
    }

    // Files can refer to a new one by its UID.
    private static void Register(string file)
    {
        var assets = AssetDatabase.Current;
        try
        {
            var full = assets.ToAbsolutePath(file);
            var uid = AssetDatabase.IsSelfDescribing(file) ? AssetDatabase.ReadEmbeddedUid(full) : assets.ReadOrCreateMeta(full, create: false)?.Uid;
            if (AssetUid.IsUid(uid) && assets.GetPath(uid!) != file)
                assets.Register(uid!, file);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            // Whoever reads the file says what is wrong with it.
        }
    }

    private void ApplyOne(string file, HashSet<EntityScene> scenes, List<AssetReload> results)
    {
        if (_tree.Servers.Get<UiServer>() is { HotReloadEnabled: false } ui && UiHotReload.Classify(file) is not UiReloadKind.None and var kind
            && (kind != UiReloadKind.Textures || file.StartsWith("Assets/UI/", StringComparison.OrdinalIgnoreCase)))
        {
            ui.Reload(kind);
            results.Add(new AssetReload(file, "the UI was loaded again", Failed: false));
        }

        if (file.EndsWith(FileExtensions.Music, StringComparison.OrdinalIgnoreCase))
        {
            ReloadMusic(file, results);
            return;
        }

        // Buffers and materials beside a model are not resources of their own.
        if (Path.GetExtension(file).ToLowerInvariant() is ".bin" or ".mtl")
        {
            var folder = Path.GetDirectoryName(file);
            foreach (var model in ResourceLoader.CachedScenes().Where(scene => scene.Model is not null && Path.GetDirectoryName(scene.ResourcePath) == folder))
                scenes.Add(model);
            return;
        }

        switch (ResourceLoader.FindCached(file))
        {
            case null:
                return;
            case EntityScene scene:
                scenes.Add(scene);
                return;
            case Texture2D texture:
                texture.ImportSettings = TextureImportSettings.FromMeta(AssetDatabase.Current.ReadOrCreateMeta(file, create: false), file);
                texture.Reload();
                results.Add(new AssetReload(file, "the texture is uploaded again", Failed: false));
                return;
            case Shader shader:
                try
                {
                    shader.Reload();
                    results.Add(new AssetReload(file, "the shader's pipelines are built again", Failed: false));
                }
                catch (Exception e) when (IsReadError(e))
                {
                    results.Add(new AssetReload(file, e.Message, Failed: true));
                }

                return;
        }

        var reloaded = ResourceLoader.ReloadInPlace(file);
        if (reloaded.Status is ResourceReloadStatus.Reloaded or ResourceReloadStatus.Failed)
        {
            var failed = reloaded.Status == ResourceReloadStatus.Failed;
            results.Add(new AssetReload(file, failed ? reloaded.Error! : $"the {reloaded.Resource!.GetType().Name} has its new values", failed));
        }
        else if (reloaded.Status == ResourceReloadStatus.NotCached && ResourceLoader.Evict(file))
        {
            results.Add(new AssetReload(file, "the next load reads it", Failed: false));
        }
    }

    private void ReloadMusic(string file, List<AssetReload> results)
    {
        var full = AssetDatabase.Current.ToAbsolutePath(file);
        ResourceLoader.Evict(file);
        if (AssetDatabase.ReadEmbeddedUid(full) is not { } uid)
            return;
        _music.Apply(new EditorLinkCommand(EditorCommandKind.ReloadMusic, uid));
        if (_music.PendingReloads > 0)
            results.Add(new AssetReload(file, "its players change over at their next pass", Failed: false));
    }

    private static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException
        or KeyNotFoundException or InvalidOperationException or NotSupportedException or ArgumentException or InvalidCastException;

    // ── Scenes and models ────────────────────────────────────────────────────────────────────────────────────

    // A scene holds copies of the scenes and models in it, so those around a changed one are read again too, from the inside out.
    private void ReloadScenes(HashSet<EntityScene> changed, List<AssetReload> results)
    {
        var all = ResourceLoader.CachedScenes();
        var turn = 0;
        var turns = new Dictionary<EntityScene, int>(ReferenceEqualityComparer.Instance);
        foreach (var scene in changed.OrderBy(static scene => scene.Model is null)) // models have no scenes in them
            Reload(scene);
        for (var pass = 0; pass <= all.Length; pass++)
        {
            var next = Array.Find(all, scene => scene.Instances.Exists(part => turns.GetValueOrDefault(part.Scene) > turns.GetValueOrDefault(scene)));
            if (next is null)
                break;
            Reload(next);
        }

        void Reload(EntityScene scene)
        {
            var failure = ReloadScene(scene, out var changes);
            turns[scene] = ++turn;
            if (failure is not null)
                results.Add(new AssetReload(scene.ResourcePath!, failure, Failed: true));
            else if (changed.Contains(scene) || changes != default)
                results.Add(new AssetReload(scene.ResourcePath!, changes.ToString(), Failed: false));
        }
    }

    private string? ReloadScene(EntityScene scene, out SceneChanges changes)
    {
        changes = default;
        var path = scene.ResourcePath!;
        EntityScene now;
        try
        {
            if (scene.Model is not null)
                ModelImporter.Forget(AssetDatabase.Current.ToAbsolutePath(path));
            now = (EntityScene)ResourceLoader.ReadAgain(path);
        }
        catch (Exception e) when (IsReadError(e))
        {
            return e.Message;
        }

        if (scene.Model is { } model && now.Model is not null)
            now = ModelReload.Keep(model, now);
        ResourceFiles.Remember(scene); // edit mode asks for what stays in the world as it is
        var before = scene.Before();
        scene.Become(now);
        ReloadEnvironment(scene, before.Environment, now.Environment);
        foreach (var live in _spawned.Of(scene))
            changes += SceneDiff.Apply(_tree.World, live, before);
        return null;
    }

    // As with components: what is different in the file is changed, and what the game did to the rest stays.
    private void ReloadEnvironment(EntityScene scene, SceneEnvironment? before, SceneEnvironment? now)
    {
        var isCurrent = _current is not null && ReferenceEquals(_current.Scene, scene);
        if (before is null || now is null)
        {
            if (isCurrent && now is not null)
                _tree.World.SetResource(now);
            else if (before is not null && _tree.WorldOrNull is { } world && world.HasResource<SceneEnvironment>() && ReferenceEquals(world.Resource<SceneEnvironment>(), before))
                world.SetResource<SceneEnvironment>(null!);
        }
        else
        {
            var original = isCurrent ? Original() : null;
            foreach (var property in TypeRegistry.Get(before.GetType())!.Properties)
            {
                if (original is null || !property.ValueEquals(original, now))
                    property.CopyValue(now, before);
            }
        }

        if (isCurrent)
            _currentFile = ReadFile(scene);
    }

    private SceneEnvironment? Original()
    {
        try
        {
            return _currentFile is null ? null : EntityScene.Parse(_currentFile).Environment;
        }
        catch (Exception e) when (IsReadError(e))
        {
            return null;
        }
    }

    private void RememberScene()
    {
        var current = _tree.CurrentSceneEntities;
        if (ReferenceEquals(current, _current))
            return;
        _current = current;
        _currentFile = ReadFile(current?.Scene);
    }

    private static byte[]? ReadFile(EntityScene? scene) =>
        scene is { Environment: not null, ResourcePath: { } path } && ContentFiles.Exists(AssetDatabase.Current.ToAbsolutePath(path))
            ? ContentFiles.ReadAllBytes(AssetDatabase.Current.ToAbsolutePath(path))
            : null;
}
