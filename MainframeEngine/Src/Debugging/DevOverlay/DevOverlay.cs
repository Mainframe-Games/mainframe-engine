namespace MainframeEngine;

/// <summary>
/// The F12 developer overlay: an RmlUi layer on top of everything with collapsible panels (renderer, shadows, GPU memory,
/// audio, physics, network, plus game panels from <see cref="AddPanel"/>). Values refresh at <c>refreshInterval</c>
/// while visible; hidden, it does no work. Reach it with <c>Tree.Servers.Get&lt;DevOverlay&gt;()</c>.
/// </summary>
public sealed class DevOverlay : IServer, IFrameServer
{
    public const int LayerOrder = int.MaxValue;

    private readonly SceneTree _tree;
    private readonly float _refreshInterval;
    private readonly List<DevOverlayPanel> _panels = [];
    private DevOverlayDocument? _document;
    private float _sinceRefresh;
    private bool _visible;
    private Action? _toggleEditMode;
    private Action<string?>? _openStudio;

    public DevOverlay(SceneTree tree, float refreshInterval = 0.25f)
    {
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        _refreshInterval = refreshInterval;
    }

    public IReadOnlyList<DevOverlayPanel> Panels => _panels;

    /// <summary>The servers of the overlay's tree (the built-in panels read their numbers from them).</summary>
    internal ServerRegistry Servers => _tree.Servers;

    internal SceneTree Tree => _tree;

    /// <summary>Whether this build of the game has edit mode (docs/tools/edit-mode.md): only Debug builds do.</summary>
    public bool HasEditMode => _toggleEditMode is not null;

    /// <summary>Whether this build of the game has Studio (docs/audio/daw.md): only Debug builds of games with its package do.</summary>
    public bool HasStudio => _openStudio is not null;

    /// <summary>Raised at the refresh interval (default 4 Hz) while visible; built-in panels update their values here.</summary>
    public event Action? Refreshed;

    /// <summary>Raised every frame while visible with the frame's delta time (never while hidden).</summary>
    public event Action<float>? Frame;

    public bool Visible
    {
        get => _visible;
        set
        {
            var changed = _visible != value;
            _visible = value;
            if (value)
                _document ??= new DevOverlayDocument(this);
            _document?.Screen.Visible = value;
            _sinceRefresh = _refreshInterval; // refresh on the next frame after showing
            if (changed)
                VisibleChanged?.Invoke();
        }
    }

    /// <summary>Raised when <see cref="Visible"/> changes (and once on dispose, hidden).</summary>
    public event Action? VisibleChanged;

    /// <summary>Opens or closes edit mode at the next update, as F9 does. Nothing happens in a build without it (<see cref="HasEditMode"/>).</summary>
    public void ToggleEditMode() => _toggleEditMode?.Invoke();

    /// <summary>Opens Studio at the next update; nothing happens in a build without it (<see cref="HasStudio"/>).</summary>
    /// <param name="song">A song of the project, such as <c>Assets/Music/Theme.mfsong</c>; null for the one that was open, and to close Studio when it is open.</param>
    public void OpenStudio(string? song = null) => _openStudio?.Invoke(song);

    /// <summary>
    /// Adds a collapsible section whose body is <paramref name="rml"/>. <paramref name="bind"/> runs once the overlay
    /// document can bind models (<see cref="DevOverlayPanel.Model"/> is set): bind values there, call
    /// <see cref="DevOverlayPanel.Dirty"/> from <see cref="Refreshed"/>.
    /// </summary>
    public DevOverlayPanel AddPanel(string id, string title, string rml, Action<DevOverlayPanel>? bind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_panels.Exists(p => p.Id == id))
            throw new ArgumentException($"A dev overlay panel '{id}' already exists.", nameof(id));
        var panel = new DevOverlayPanel(id, title, rml, bind);
        _panels.Add(panel);
        if (_document is { } document)
        {
            document.BindPanel(panel);
            document.Recompose();
        }

        return panel;
    }

    public bool RemovePanel(string id)
    {
        var panel = _panels.Find(p => p.Id == id);
        if (panel is null)
            return false;
        _panels.Remove(panel);
        if (_document is { } document)
            document.Recompose();
        panel.Model?.Dispose();
        panel.Model = null;
        return true;
    }

    /// <summary>Tells how edit mode opens, and adds its panel.</summary>
    internal void SetEditMode(Action toggle)
    {
        _toggleEditMode = toggle;
        DevOverlayPanels.AddEditMode(this, toggle);
    }

    /// <summary>Tells how Studio opens, and adds its panel.</summary>
    internal void SetStudio(Action<string?> open)
    {
        _openStudio = open;
        DevOverlayPanels.AddStudio(this, () => open(null));
    }

    public void Process(in GameTime gameTime)
    {
        if (!_visible)
            return;
        var delta = (float)(_tree.StandsStill ? _tree.RealDelta : gameTime.DeltaTime); // it goes on over a game that is held
        Frame?.Invoke(delta);
        _sinceRefresh += delta;
        if (_sinceRefresh < _refreshInterval)
            return;
        _sinceRefresh = 0f;
        Refreshed?.Invoke();
    }

    public void Dispose()
    {
        if (_visible)
        {
            _visible = false;
            VisibleChanged?.Invoke(); // consumers holding resources while shown (the Profiler section) let go
        }

        _document?.Close();
        _document = null;
    }
}
