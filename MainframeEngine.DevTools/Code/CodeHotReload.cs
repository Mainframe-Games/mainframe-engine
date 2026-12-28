using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>What came of a reload.</summary>
/// <param name="Message">What it did, or why it did nothing.</param>
/// <param name="Notes">What was added, and what was lost.</param>
/// <param name="Failed">The game runs on with the code it had.</param>
internal sealed record CodeReload(string Message, IReadOnlyList<string> Notes, bool Failed);

/// <summary>
/// Reload of the game's code (docs/tools/code-reload.md, ADR 0442): builds its projects in the background when it is asked to, or when a source file is saved, and lets the new code
/// take over between two frames, with the world as it is (<see cref="CodeSwap"/>).
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class CodeHotReload : IHotReload
{
    private readonly SceneTree _tree;
    private readonly object? _host;
    private readonly List<DebouncedFileWatcher> _watchers = [];
    private readonly CodeUpdates _updates;
    private List<GameCode> _code = [];
    private Task<(Dictionary<string, string> Files, string? Error)>? _build;
    private long _started;
    private volatile bool _wanted; // also from the watchers' threads
    private int _generation;

    /// <param name="tree">The running tree.</param>
    /// <param name="host">What runs it, which may hold code of the game too.</param>
    /// <param name="watch">Whether to reload when a source file is saved.</param>
    public CodeHotReload(SceneTree tree, object? host, bool watch)
    {
        (_tree, _host) = (tree, host);
        _updates = new CodeUpdates(tree);
        if (!watch)
            return;
        FindCode();
        foreach (var part in _code)
        {
            var folder = Path.GetDirectoryName(part.Project)!;
            try
            {
                var watcher = new DebouncedFileWatcher(folder);
                watcher.Changed += paths =>
                {
                    if (!paths.Any(path => IsSource(folder, path)))
                        return;
                    _wanted = true;
                    _tree.Frames.Request();
                };
                _watchers.Add(watcher);
            }
            catch (IOException e)
            {
                Log.Warning($"[Code] No reload when a file in {folder} is saved: {e.Message}");
            }
        }

        if (_watchers.Count > 0)
            Log.Info($"[Code] Reloads when a source file is saved in {string.Join(", ", _watchers.Select(static watcher => watcher.Directory))}.");
        else if (_code.Count == 0)
            Log.Warning($"[Code] --watch-code: {Nothing}");
    }

    private const string Nothing = "no assembly of the game names its project (a Debug build with build/MainframeGame.props does, docs/tools/code-reload.md).";

    /// <summary>Whether there is a build to wait for.</summary>
    public bool IsBusy => _wanted || _build is not null;

    /// <summary>What came of the last one.</summary>
    public CodeReload Last { get; private set; } = new("Nothing was reloaded.", [], Failed: false);

    /// <summary>Builds the game's code as it is on disk now, and reloads it when that is done.</summary>
    public void Reload() => _wanted = true;

    public void Update(double delta)
    {
        _updates.Apply();
        if (_build is null && _wanted)
        {
            _wanted = false;
            FindCode();
            if (_code.Count == 0)
            {
                Finish(new CodeReload($"Nothing to reload: {Nothing}", [], Failed: true));
                return;
            }

            _started = Stopwatch.GetTimestamp();
            var code = _code.ToArray();
            _build = Task.Run(() => CodeBuild.Run(code));
            _ = _build.ContinueWith(_ => _tree.Frames.Request(), TaskScheduler.Default);
        }

        if (_build is not { IsCompleted: true } || _tree.IsLoading)
            return;
        RenderLane.Join();
        Take();
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _updates.Dispose();
    }

    private static bool IsSource(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
        return relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) && !relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase);
    }

    // The assemblies that name their project. The executable is one of them only when the game is all in it.
    private void FindCode()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || assembly.IsCollectible || CodeBuild.ProjectOf(assembly) is not { } project || _code.Exists(known => known.Name == assembly.GetName().Name))
                continue;
            if (assembly == Assembly.GetEntryAssembly() && !Array.Exists(assembly.GetTypes(), static type => type.IsSubclassOf(typeof(EcsSystem))))
                continue;
            _code.Add(new GameCode(assembly, project));
        }
    }

    private void Take()
    {
        var build = _build!;
        _build = null;
        RunSession.Current?.SkipAllocations();
        if (build.Exception?.InnerException is { } failure)
        {
            Finish(new CodeReload(failure is Win32Exception ? $"dotnet could not be started: {failure.Message}" : failure.Message, [], Failed: true));
            return;
        }

        var (files, error) = build.Result;
        if (error is not null)
        {
            Finish(new CodeReload(error, [], Failed: true));
            return;
        }

        if (!_updates.HasChanged && _code.TrueForAll(part => part.Assembly.ManifestModule.ModuleVersionId == VersionOf(files[part.Name])))
        {
            Finish(new CodeReload("The code is the same.", [], Failed: false));
            return;
        }

        var context = new CodeContext(files, ++_generation);
        try
        {
            var built = Stopwatch.GetTimestamp();
            var result = CodeSwap.Apply(_tree, [.. _code.Select(static part => part.Assembly)], old => context.LoadGame(old.GetName().Name!), [.. _host is null ? Array.Empty<object>() : [_host]]);
            var before = _code.ConvertAll(static part => part.Assembly);
            _code = _code.ConvertAll(part => part with { Assembly = context.LoadGame(part.Name) });
            _updates.Swapped();
            foreach (var old in before.Where(static assembly => assembly.IsCollectible))
                System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(old)?.Unload();
            var times = FormattableString.Invariant($"built in {Stopwatch.GetElapsedTime(_started, built).TotalSeconds:0.0} s, swapped in {Stopwatch.GetElapsedTime(built).TotalMilliseconds:0} ms");
            Finish(new CodeReload($"{Count(result.Systems, "system")} run the new code, {Count(result.Entities, "entity", "entities")} and {Count(result.Objects, "object")} were converted ({times})", result.Notes, Failed: false));
            foreach (var part in _code)
                RunSession.Current?.AddReload($"{part.Name}.dll");
        }
        catch (InvalidOperationException e)
        {
            context.Unload();
            Finish(new CodeReload(e.Message, [], Failed: true));
        }
    }

    private void Finish(CodeReload reload)
    {
        Last = reload;
        if (reload.Failed)
            Log.Warning($"[Code] Not reloaded, the game runs on with what it had: {reload.Message}");
        else
            Log.Info($"[Code] {reload.Message}");
        foreach (var note in reload.Notes)
            Log.Info($"[Code]   {note}");
    }

    private static string Count(int count, string one, string? more = null) => FormattableString.Invariant($"{count} {(count == 1 ? one : more ?? one + "s")}");

    private static Guid VersionOf(string path)
    {
        using var file = File.OpenRead(path);
        using var image = new System.Reflection.PortableExecutable.PEReader(file);
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(image);
        return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    }
}
