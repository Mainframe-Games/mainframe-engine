using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>
/// A document of a <see cref="ToolShell"/>: a panel or a dialog. It is embedded in an assembly, can be placed at a rectangle, and says what was clicked:
/// <see cref="OnCommand"/> for elements with <c>data-command="id"</c>, <see cref="OnClick"/> for the rest.
/// </summary>
internal abstract class ToolDocument
{
    private readonly List<RmlEventListener> _listeners = [];
    private ToolRect? _rect;
    private ToolRect? _placedAt;

    /// <param name="shell">The tool, which shows it once it is given to <see cref="ToolShell.Add{T}"/>.</param>
    /// <param name="source">As <see cref="UiView.Source"/>, such as <c>mf-tools/message.rml</c>.</param>
    protected ToolDocument(ToolShell shell, string source)
    {
        Shell = shell;
        View = new UiView { Name = Path.GetFileNameWithoutExtension(source), Source = source, AutoFocus = false };
        View.Loaded += Attach;
        View.Reloaded += Attach;
    }

    public ToolShell Shell { get; }

    public UiView View { get; }

    public bool Visible
    {
        get => View.Visible;
        set => View.Visible = value;
    }

    /// <summary>The loaded document; it is loaded if it has to be. Null while there is no UI.</summary>
    public RmlDocument Document => View.Document;

    internal void Open(UiScreen screen)
    {
        View.Attach(screen);
        if (screen.Context is not null)
            OnOpened();
    }

    /// <summary>It is on a screen, and not loaded yet: the time for its data models.</summary>
    protected virtual void OnOpened()
    {
    }

    /// <summary>Its elements are there, for the first time or anew: the time for <see cref="Listen(string, string, RmlEventCallback, bool)"/>.</summary>
    protected virtual void OnLoaded(RmlDocument document)
    {
    }

    /// <summary>An element with <c>data-command</c> was clicked.</summary>
    protected virtual void OnCommand(string command) => Shell.Execute(command);

    /// <summary>Something else was clicked.</summary>
    protected virtual void OnClick(RmlEvent e)
    {
    }

    private void Attach()
    {
        foreach (var listener in _listeners)
            listener.Remove();
        _listeners.Clear();
        _placedAt = null;
        Listen(Document.AsElement(), "click", Click);
        OnLoaded(Document);
        Place();
    }

    private void Click(RmlEvent e)
    {
        if (FindAttribute(e.Target, "data-command") is not { } command)
        {
            OnClick(e);
            return;
        }

        e.StopPropagation();
        OnCommand(command);
    }

    /// <summary>Puts its body at a rectangle.</summary>
    public void SetRect(ToolRect rect)
    {
        _rect = rect;
        Place();
    }

    private void Place()
    {
        if (_rect is not { } rect || rect == _placedAt || !View.IsLoaded)
            return;
        _placedAt = rect;
        Place(Document.AsElement(), rect);
    }

    /// <summary>Puts an element at a rectangle; an empty one hides it.</summary>
    protected static void Place(RmlElement element, ToolRect rect)
    {
        if (element.IsNull)
            return;
        element.SetClass("hidden", rect.IsEmpty);
        element.SetProperty("left", RmlText.Dp(rect.X));
        element.SetProperty("top", RmlText.Dp(rect.Y));
        element.SetProperty("width", RmlText.Dp(rect.Width));
        element.SetProperty("height", RmlText.Dp(rect.Height));
    }

    /// <summary>Calls <paramref name="handler"/> until the document is loaded anew.</summary>
    protected void Listen(RmlElement element, string name, RmlEventCallback handler, bool inCapturePhase = false)
    {
        if (!element.IsNull && element.AddEventListener(name, handler, inCapturePhase) is { } listener)
            _listeners.Add(listener);
    }

    /// <summary>As <see cref="Listen(RmlElement, string, RmlEventCallback, bool)"/>, for the element with an id.</summary>
    protected void Listen(string id, string name, RmlEventCallback handler, bool inCapturePhase = false) => Listen(View.FindLive(id), name, handler, inCapturePhase);

    /// <summary>Makes an element with the class <c>splitter</c> move an edge between two panels.</summary>
    /// <param name="id">The element.</param>
    /// <param name="moved">The mouse in dp, for as long as the button is down.</param>
    /// <param name="ended">The button is up: the time to save where it is.</param>
    protected void ListenToSplitter(string id, Action<float, float> moved, Action ended)
    {
        Listen(id, "dragstart", static e => e.CurrentElement.SetClass("dragging", true));
        Listen(id, "drag", e =>
        {
            var (x, y) = Shell.MouseOf(e);
            moved(x, y);
        });
        Listen(id, "dragend", e =>
        {
            e.CurrentElement.SetClass("dragging", false);
            ended();
        });
    }

    /// <summary>The value of an attribute on an element, or on the nearest one around it that has it.</summary>
    protected static string? FindAttribute(RmlElement element, string attribute) =>
        FindWithAttribute(element, attribute) is { IsNull: false } found ? found.GetAttribute(attribute) : null;

    /// <summary>The element that has an attribute: this one, or the nearest around it.</summary>
    protected static RmlElement FindWithAttribute(RmlElement element, string attribute)
    {
        for (var e = element; !e.IsNull; e = e.Parent)
        {
            if (e.HasAttribute(attribute))
                return e;
            if (e.TagName == "body")
                break;
        }

        return default;
    }

    /// <summary>Hides it. A text field in it would otherwise keep the focus, and take every key.</summary>
    public void HideAndReleaseFocus()
    {
        if (View is { IsLoaded: true, Host.Context: { IsDisposed: false } context } && context.FocusElement is { IsNull: false } focus && focus.OwnerDocument == Document)
            focus.Blur();
        Visible = false;
    }

    internal void SetElementClass(string id, string className, bool active)
    {
        if (View.FindLive(id) is { IsNull: false } element)
            element.SetClass(className, active);
    }

    protected void SetText(string id, string text)
    {
        if (View.FindLive(id) is { IsNull: false } element)
            element.SetInnerRml(RmlText.Escape(text));
    }
}
