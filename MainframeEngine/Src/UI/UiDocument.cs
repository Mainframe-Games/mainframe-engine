using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// An RmlUi document (<c>.rml</c>) shown on the nearest ancestor <see cref="UiLayer"/> (or <see cref="UiPanel3D"/>, G11.6). The document loads lazily —
/// on first element access, or by the UI server before the next frame — so data models created in
/// <see cref="Node.OnReady"/> exist before the document binds to them:
/// <code>
/// protected override void OnReady()
/// {
///     Model = CreateDataModel("hud").Bind("health", () =&gt; _player.Health);
///     GetElementById("quit")!.Click += _ =&gt; Tree!.Quit();     // loads the document
/// }
/// protected override void OnProcess(in GameTime t) =&gt; Model.Dirty("health");
/// </code>
/// It unloads when the node leaves the tree. With hot reload the document is reloaded in place: data models (C# state)
/// and <see cref="UiElement"/> subscriptions survive.
/// </summary>
[EditorIcon("layout", Family = EditorIconFamily.Ui)]
public class UiDocument : Node
{
    private IUiHostNode? _host;

    /// <summary>A document that shows nothing yet.</summary>
    public UiDocument()
    {
        View = new UiView { Node = this };
        View.Loaded += () =>
        {
            OnLoaded();
            Loaded?.Invoke();
        };
        View.Reloaded += () => Reloaded?.Invoke();
        View.Preparing = PrepareFrame;
    }

    /// <summary>The document itself, which entities show without a node.</summary>
    public UiView View { get; }

    /// <summary>The document file, e.g. <c>Assets/UI/hud.rml</c> (through the UI file interface).</summary>
    [Export]
    public string Source
    {
        get => View.Source;
        set => View.Source = value;
    }

    /// <summary>Inline RML used when <see cref="Source"/> is empty (tools, tests, generated UI).</summary>
    public string? Rml
    {
        get => View.Rml;
        set => View.Rml = value;
    }

    [Export]
    public bool Visible
    {
        get => View.Visible;
        set => View.Visible = value;
    }

    /// <summary>A visible modal document takes all input: lower layers and the game see none.</summary>
    [Export]
    public bool Modal
    {
        get => View.Modal;
        set => View.Modal = value;
    }

    /// <summary>Focus the document when shown (keyboard and gamepad navigation start in it). Off for passive HUDs.</summary>
    [Export]
    public bool AutoFocus
    {
        get => View.AutoFocus;
        set => View.AutoFocus = value;
    }

    /// <summary>Raised after the document loads (first time and after <see cref="Source"/> changes).</summary>
    [Signal]
    public event Action? Loaded;

    /// <summary>Raised after a hot reload replaced the document.</summary>
    [Signal]
    public event Action? Reloaded;

    public bool IsLoaded => View.IsLoaded;

    /// <summary>The layer this document is shown on (null under a <see cref="UiPanel3D"/>).</summary>
    public UiLayer? Layer => _host as UiLayer;

    /// <summary>The world-space panel this document is shown on (null on a screen layer).</summary>
    public UiPanel3D? Panel => _host as UiPanel3D;

    /// <summary>The loaded document (loads it if needed; null document when it cannot load).</summary>
    public RmlDocument Document => View.Document;

    /// <summary>The document's data models (created with <see cref="CreateDataModel"/>).</summary>
    public IReadOnlyList<RmlDataModel> DataModels => View.DataModels;

    /// <summary>The text of the tooltip shown now (ADR 0121), or null.</summary>
    public string? ShownTooltip => View.ShownTooltip;

    /// <summary>The title element of the widget library's panel template.</summary>
    public const string PanelTitleId = UiView.PanelTitleId;

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        View.Name = Name;
        for (var node = Parent; node is not null && _host is null; node = node.Parent)
            _host = node as IUiHostNode;
        if (_host is null)
        {
            Log.Error($"[UI] UiDocument '{Name}' ({Source}) is not below a UiLayer or UiPanel3D; it will not be shown.");
            return;
        }

        _host.Documents.Add(this);
        View.Attach(_host.Host);
    }

    protected override void OnExitTree()
    {
        DetachFromLayer();
        base.OnExitTree();
    }

    internal void DetachFromLayer()
    {
        View.Detach();
        _host?.Documents.Remove(this);
        _host = null;
    }

    /// <summary>
    /// Creates a data model in this document's layer or panel (names are unique per layer and per panel). Bind it before the document loads
    /// — in <see cref="Node.OnReady"/> — or the document is reloaded once the frame starts so views pick it up. The
    /// model is removed when the document leaves the tree.
    /// </summary>
    public RmlDataModel CreateDataModel(string name) => View.CreateDataModel(name);

    /// <summary>The element with <paramref name="id"/> as a cached <see cref="UiElement"/>, or null.</summary>
    public UiElement? GetElementById(string id) => View.GetElementById(id);

    /// <summary>The first element matching a CSS selector, or null (not cached; prefer ids for subscriptions).</summary>
    public UiElement? QuerySelector(string selector) => View.QuerySelector(selector);

    public void Show() => Visible = true;

    public void Hide() => Visible = false;

    /// <summary>Loads the document if it is not loaded yet; false when there is no context or loading failed.</summary>
    public bool EnsureLoaded() => View.EnsureLoaded();

    /// <summary>Called after the document loads (before <see cref="Loaded"/>).</summary>
    protected virtual void OnLoaded()
    {
    }

    /// <summary>Reloads the document from its source (hot reload); data models and element subscriptions survive.</summary>
    public void Reload() => View.Reload();

    /// <summary>Re-reads the style sheets only, keeping the DOM (hot reload of <c>.rcss</c>).</summary>
    public void ReloadStyleSheet() => View.ReloadStyleSheet();

    /// <summary>Called once per frame before the contexts update.</summary>
    internal virtual void PrepareFrame()
    {
    }
}
