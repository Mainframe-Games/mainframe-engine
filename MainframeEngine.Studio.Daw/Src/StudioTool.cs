using System.Diagnostics.CodeAnalysis;

namespace MainframeEngine.Studio.Daw;

/// <summary>Studio in a game: opens the <see cref="DawWindow"/> over it, and holds the game meanwhile. The song stays open while the window is closed.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class StudioTool : IStudio, IDebugMethods
{
    private readonly SceneTree _tree;
    private readonly string? _settingsPath;
    private readonly string? _projectRoot;
    private readonly bool _scansPlugins; // not in tests
    private DawWindow? _window;
    private bool _wasHeld;
    private bool _wasAsked; // whether to save, and that has been on the screen
    private bool _mayQuit;

    public StudioTool(SceneTree tree)
        : this(tree, null, DawSettings.DefaultPath) => _scansPlugins = true;

    /// <param name="tree">The game's.</param>
    /// <param name="projectRoot">The project's folder; null for where the game was built from.</param>
    /// <param name="settingsPath">See <see cref="DawSettings"/>.</param>
    internal StudioTool(SceneTree tree, string? projectRoot, string? settingsPath) => (_tree, _projectRoot, _settingsPath) = (tree, projectRoot, settingsPath);

    public bool IsOpen { get; private set; }

    public IReadOnlyList<DebugMethod> DebugMethods => new StudioMethods(this, _tree).All;

    /// <summary>Null until it was opened once.</summary>
    internal DawWindow? Window => _window;

    public void Open()
    {
        if (IsOpen)
            return;
        _tree.OpenTool?.Close();
        IsOpen = true;
        _window ??= new DawWindow(_tree, _projectRoot ?? FindProject(), _settingsPath);
        _wasHeld = _tree.IsHeld;
        _tree.Hold();
        if (!_tree.Input.DevicesIgnored)
            _tree.Input.ReleaseAll(); // the keys that are down are let go of in here
        _tree.Input.MouseModeOverride = MouseMode.Visible;
        _window.Show();
        if (_scansPlugins && PluginScanner.IsFirstScan)
            _window.ScanPlugins(force: false, isQuiet: true);
    }

    public void OpenSong(string path, string? view = null)
    {
        Open();
        _window!.OpenSong(path);
        if (view is not null)
            _window.Guard("Could not show that", () => _window.ShowView(SongViewRequest.Parse(view)));
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _window!.Hide();
        _tree.Input.MouseModeOverride = null;
        if (!_wasHeld)
            _tree.Release();
    }

    public void Update(double delta)
    {
        if (_window!.WantsToClose)
        {
            Close();
            return;
        }

        _wasAsked = _window.IsDialogOpen;
        _tree.Frames.Request(); // a game that draws on demand draws every frame meanwhile
        _window.Update((float)delta);
    }

    public void HandleInput(InputEvent inputEvent) => _window!.HandleInput(inputEvent);

    /// <summary>The game is about to end. False for not yet: it is asked whether to save the song. Whoever closes it again means it.</summary>
    public bool MayQuit()
    {
        if (_mayQuit)
            return true;
        _window?.CapturePlugins(onlyShown: true);
        if (_window is not { HasUnsaved: true } window)
            return true;
        if (window.IsDialogOpen)
            return _wasAsked; // SDL tells of one click on the button of the window twice
        Open();
        window.AskToSave(() =>
        {
            _mayQuit = true;
            _tree.Quit();
        });
        return false;
    }

    public void Dispose()
    {
        Close();
        _window?.Dispose();
        _window = null;
    }

    // Where the game's files come from, and not the folder of the build that they are copied to.
    private string FindProject()
    {
        if (AssetHotReload.Of(_tree)?.ProjectFolder is { } source)
            return source;
        var root = AssetDatabase.Current.ProjectRoot;
        for (var folder = new DirectoryInfo(root); folder is not null; folder = folder.Parent)
        {
            if (folder.EnumerateFiles("*.csproj").Any() && File.Exists(Path.Combine(folder.FullName, ProjectSettings.FileName)))
                return folder.FullName;
        }

        return root;
    }
}
