namespace MainframeEngine.DevTools;

/// <summary>
/// Builds changed surface shaders beside their source, as mf-shaders does, on a thread of its own (docs/assets/hot-reload.md#shaders). With no slangc on the machine it
/// says so once; a build made with mf-shaders is reloaded all the same.
/// </summary>
internal sealed class ShaderBuilds(IReadOnlyList<string> sources, Action done) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<string> _built = []; // under the gate, as is the rest
    private readonly List<(string Path, string Error)> _failed = [];
    private bool _building;
    private bool _again;
    private bool _disposed;
    private bool _warned;

    public bool IsBuilding
    {
        get
        {
            lock (_gate)
                return _building || _finished != 0;
        }
    }

    /// <summary>A shader changed, or a module that shaders import: what is out of date is built.</summary>
    public void Changed(string path)
    {
        if (SurfaceShaderBuild.FindSlangc() is null || IncludeFolder() is not { } include)
        {
            if (!_warned && !ComputeShaderBuild.IsComputeShader(path))
                Log.Warning($"[Assets] '{path}' changed, but slangc or the engine's shader includes were not found: build it with mf-shaders (dotnet msbuild -t:MainframeShaders), and the game reloads it.");
            _warned = true;
            return;
        }

        lock (_gate)
        {
            _again = true;
            if (_building || _disposed)
                return;
            _building = true;
        }

        _ = Task.Run(() => Build(include));
    }

    /// <summary>The files that builds wrote, and the shaders that did not compile.</summary>
    public bool TryTake(out List<string> files, out List<(string Path, string Error)> failed)
    {
        (files, failed) = (null!, null!);
        if (Volatile.Read(ref _finished) == 0)
            return false;
        lock (_gate)
        {
            (files, failed) = ([.. _built], [.. _failed]);
            _built.Clear();
            _failed.Clear();
            _finished = 0;
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
            _disposed = true;
    }

    private int _finished; // asked each frame, without the gate

    private void Build(string include)
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_again || _disposed)
                {
                    _building = false;
                    break;
                }

                _again = false;
            }

            foreach (var file in sources.SelectMany(static folder => Directory.EnumerateFiles(folder, "*" + Shader.Extension, SearchOption.AllDirectories)))
                BuildOne(file, include);
        }

        done();
    }

    private void BuildOne(string file, string include)
    {
        try
        {
            var text = File.ReadAllText(file);
            if (ComputeShaderBuild.IsComputeShader(file) || !SurfaceShaderSource.IsSurfaceShader(text))
                return;
            var warnings = new List<string>();
            if (!SurfaceShaderBuild.Build(file, include, warnings: warnings))
                return;
            foreach (var warning in warnings)
                Log.Warning($"[Assets] {warning}");
            var kind = SurfaceShaderSource.Parse(text, Path.GetFileName(file)).Kind;
            lock (_gate)
            {
                _built.AddRange([.. SurfaceShaderBuild.SpvFiles(file, kind), file, file + SurfaceShaderLayout.Extension, file + SurfaceShaderBuild.LockExtension]);
                _finished = 1;
            }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _failed.Add((file, e.Message));
                _finished = 1;
            }
        }
    }

    // What a game's build puts beside its project, else the checkout that the engine was built from.
    private string? IncludeFolder() => sources
        .Select(static folder => Path.Combine(folder, "..", ".mainframe", "shaders", "include"))
        .Concat(UiServerOptions.SourceDirectoriesOf(typeof(Shader).Assembly).Select(static folder => Path.Combine(folder, "Shaders", "include")))
        .Select(Path.GetFullPath)
        .FirstOrDefault(static folder => File.Exists(Path.Combine(folder, "mainframe", "spatial.slang")));
}
