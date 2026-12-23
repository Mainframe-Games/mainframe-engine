using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// An RmlUi document (<c>.rml</c>) on a layer or a panel, with its data models and elements: what a <see cref="UiDocument"/> node and the
/// <see cref="Ecs.UiPage"/> of an entity show. It loads lazily, on first element access or by the UI server before the next frame, so data models
/// created before then are there when it binds to them. With hot reload it is loaded again in place; data models and <see cref="UiElement"/>
/// subscriptions survive. Main thread only.
/// </summary>
public sealed class UiView
{
    private readonly List<RmlDataModel> _models = [];
    private readonly Dictionary<string, UiElement> _elements = new(StringComparer.Ordinal);
    private RmlDocument _document;
    private IUiContextHost? _host;
    private string _source = "";
    private bool _visible = true;
    private bool _modal;
    private bool _loadFailed;
    private bool _modelsChanged;
    private UiTooltips? _tooltips;

    internal UiView()
    {
    }

    /// <summary>What it is called in the log.</summary>
    internal string Name { get; set; } = "";

    /// <summary>The node that shows it; null for an entity's.</summary>
    internal UiDocument? Node { get; init; }

    /// <summary>Called each frame before its context updates, whether it could be loaded or not.</summary>
    internal Action? Preparing { get; set; }

    /// <summary>The document file, e.g. <c>Assets/UI/hud.rml</c> (through the UI file interface).</summary>
    public string Source
    {
        get => _source;
        set
        {
            value ??= "";
            if (_source == value)
                return;
            _source = value;
            _loadFailed = false;
            if (IsLoaded)
                Unload(keepModels: true);
        }
    }

    /// <summary>Inline RML used when <see cref="Source"/> is empty (tools, tests, generated UI).</summary>
    public string? Rml { get; set; }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value)
                return;
            _visible = value;
            ApplyVisibility();
        }
    }

    /// <summary>A visible modal document takes all input: lower layers and the game see none.</summary>
    public bool Modal
    {
        get => _modal;
        set
        {
            if (_modal == value)
                return;
            _modal = value;
            ApplyVisibility();
        }
    }

    /// <summary>Focus the document when shown (keyboard and gamepad navigation start in it). Off for passive HUDs.</summary>
    public bool AutoFocus { get; set; } = true;

    /// <summary>Raised after the document loads (first time and after <see cref="Source"/> changes).</summary>
    public event Action? Loaded;

    /// <summary>Raised after a hot reload replaced the document.</summary>
    public event Action? Reloaded;

    public bool IsLoaded => !_document.IsNull;

    /// <summary>The screen or panel it is shown on.</summary>
    internal IUiContextHost? Host => _host;

    /// <summary>The loaded document (loads it if needed; null document when it cannot load).</summary>
    public RmlDocument Document => EnsureLoaded() ? _document : default;

    /// <summary>The document's data models (created with <see cref="CreateDataModel"/>).</summary>
    public IReadOnlyList<RmlDataModel> DataModels => _models;

    internal void Attach(IUiContextHost host)
    {
        _host = host;
        host.Views.Add(this);
    }

    internal void Detach()
    {
        Unload(keepModels: false);
        _host?.Views.Remove(this);
        _host = null;
    }

    // ── Data models ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a data model in this document's layer or panel (names are unique per layer and per panel). Bind it before the document loads, or the document is
    /// reloaded once the frame starts so that it picks it up. The model is removed with the document.
    /// </summary>
    public RmlDataModel CreateDataModel(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var context = _host?.Context ?? throw new InvalidOperationException(
            $"The UI document '{Name}' has no UI context (a UiDocument goes below a UiLayer or UiPanel3D, in a tree with a UiServer).");
        var model = context.CreateDataModel(name);
        _models.Add(model);
        ModelsChanged();
        return model;
    }

    /// <summary>A model has variables the loaded document does not know: it is loaded again before the next frame.</summary>
    internal void ModelsChanged() => _modelsChanged = IsLoaded;

    // ── Elements ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The element with <paramref name="id"/> as a cached <see cref="UiElement"/>, or null.</summary>
    public UiElement? GetElementById(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (!EnsureLoaded())
            return _elements.GetValueOrDefault(id);
        var element = _document.GetElementById(id);
        if (_elements.TryGetValue(id, out var cached))
        {
            // The DOM may have replaced the element (inner RML, data-for, data-if): follow it, never keep a dangling one.
            if (element != cached.Element)
                cached.Rebind(element);
            return element.IsNull ? null : cached;
        }

        if (element.IsNull)
            return null;
        var wrapper = new UiElement(this, element, id);
        _elements.Add(id, wrapper);
        return wrapper;
    }

    /// <summary>The live element with <paramref name="id"/> in the loaded document (no loading), or a null element.</summary>
    internal RmlElement FindLive(string id) => IsLoaded ? _document.GetElementById(id) : default;

    /// <summary>The first element matching a CSS selector, or null (not cached; prefer ids for subscriptions).</summary>
    public UiElement? QuerySelector(string selector)
    {
        ArgumentException.ThrowIfNullOrEmpty(selector);
        if (!EnsureLoaded())
            return null;
        var element = _document.QuerySelector(selector);
        return element.IsNull ? null : new UiElement(this, element, null);
    }

    public void Show() => Visible = true;

    public void Hide() => Visible = false;

    // ── Loading ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Loads the document if it is not loaded yet; false when there is no context or loading failed.</summary>
    public bool EnsureLoaded()
    {
        if (IsLoaded)
            return true;
        if (_loadFailed || _host?.Context is not { IsDisposed: false } context)
            return false;
        if (string.IsNullOrEmpty(Source) && string.IsNullOrEmpty(Rml))
            return false;

        try
        {
            _document = string.IsNullOrEmpty(Source)
                ? context.LoadDocumentFromMemory(_host.Server?.Files.PrepareDocument(Rml!) ?? Rml!, DocumentPath)
                : context.LoadDocument(Source);
        }
        catch (RmlException e)
        {
            _loadFailed = true;
            Log.Error($"[UI] Could not load '{(string.IsNullOrEmpty(Source) ? Name : Source)}': {e.Message}");
            return false;
        }

        _modelsChanged = false;
        _host.Server?.PreloadImages(_document, DocumentPath);
        ApplyPanelTitle();
        ApplyVisibility();
        RebindElements();
        AttachTooltips();
        Loaded?.Invoke();
        _host?.OnLoaded(this);
        return true;
    }

    // The path RmlUi joins the document's image sources with: its file, or the name an in-memory document loads under.
    private string DocumentPath => string.IsNullOrEmpty(Source) ? $"memory/{Name}.rml" : Source;

    /// <summary>Reloads the document from its source (hot reload); data models and element subscriptions survive.</summary>
    public void Reload()
    {
        if (!IsLoaded)
        {
            _loadFailed = false;
            EnsureLoaded();
            return;
        }

        // An in-memory document has no file to re-read (RmlUi would log "Unable to open file memory/…"): load it again.
        var reloaded = string.IsNullOrEmpty(Source) && !string.IsNullOrEmpty(Rml) ? default : _document.Reload();
        if (reloaded.IsNull)
        {
            // No reloadable source (in-memory document): load it again from scratch.
            Unload(keepModels: true);
            _loadFailed = false;
            EnsureLoaded();
        }
        else
        {
            _document = reloaded;
            _modelsChanged = false;
            _host?.Server?.PreloadImages(_document, DocumentPath);
            ApplyPanelTitle();
            ApplyVisibility();
            RebindElements();
            AttachTooltips();
        }

        Reloaded?.Invoke();
        _host?.OnLoaded(this);
    }

    /// <summary>Re-reads the style sheets only, keeping the DOM (hot reload of <c>.rcss</c>).</summary>
    public void ReloadStyleSheet()
    {
        if (IsLoaded && !_document.ReloadStyleSheet())
            Log.Warning($"[UI] Re-reading the style sheets of '{Source}' failed.");
    }

    /// <summary>Called by the UI server once per frame before its contexts update.</summary>
    internal void PrepareFrame()
    {
        if (!IsLoaded)
        {
            EnsureLoaded();
        }
        else
        {
            if (_modelsChanged)
                Reload(); // a data model was created after loading: rebind the views
            _tooltips?.Update();
        }

        Preparing?.Invoke();
    }

    /// <summary>The text of the tooltip shown now (ADR 0121), or null.</summary>
    public string? ShownTooltip => _tooltips?.ShownText;

    // Godot-style title tooltips when the document has a #tooltip element (UiTooltips).
    private void AttachTooltips()
    {
        _tooltips ??= new UiTooltips(_host?.Server);
        _tooltips.Attach(_document, _host?.Context);
    }

    /// <summary>After a failed load (e.g. a syntax error fixed by hot reload), allows another attempt.</summary>
    internal void ClearLoadFailure() => _loadFailed = false;

    private void ApplyVisibility()
    {
        if (!IsLoaded)
            return;
        if (_visible)
            _document.Show(_modal ? RmlModal.Modal : RmlModal.None, AutoFocus || _modal ? RmlFocus.Auto : RmlFocus.None);
        else
            _document.Hide();
    }

    /// <summary>Panel windows (<c>widgets/panel.rml</c>): the document's &lt;title&gt; goes into the title bar.</summary>
    private void ApplyPanelTitle()
    {
        var titleElement = _document.GetElementById(PanelTitleId);
        if (titleElement.IsNull)
            return;
        var title = _document.Title;
        if (title.Length == 0)
            return;
        var rml = title.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);
        // The title is already translated (RmlUi translates <title>): the opt-out marker keeps it from a second lookup.
        if (_host?.Server is { TextTranslator: not null, Translator: not null })
            rml = Localization.RmlLocalization.OptOutMarker + rml;
        titleElement.SetInnerRml(rml);
    }

    /// <summary>The title element of the widget library's panel template.</summary>
    public const string PanelTitleId = "mf-panel-title";

    private void RebindElements()
    {
        foreach (var (id, element) in _elements)
            element.Rebind(IsLoaded ? _document.GetElementById(id) : default);
    }

    private void Unload(bool keepModels)
    {
        _tooltips?.Detach();
        if (IsLoaded)
        {
            var document = _document;
            _document = default;
            RebindElements();
            if (_host?.Context is { IsDisposed: false })
                document.Close();
        }

        if (keepModels)
            return;
        foreach (var model in _models)
            model.Dispose();
        _models.Clear();
    }
}
