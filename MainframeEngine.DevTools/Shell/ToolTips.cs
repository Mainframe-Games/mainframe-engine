using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>
/// The tooltips of a <see cref="ToolShell"/>: an element with <c>data-tooltip="Title (Shortcut) — description"</c>, or one inside of it, shows it after the mouse has rested on it,
/// or once it has the focus of the keyboard. A click, a key or the wheel hides it until the mouse goes elsewhere.
/// </summary>
/// <param name="shell">The tool.</param>
internal sealed class ToolTips(ToolShell shell)
{
    /// <summary>How long the mouse has to rest, in seconds.</summary>
    public const float Delay = 0.5f;

    /// <summary>Between the element and its tooltip, and to the edges of the window, in dp.</summary>
    public const float Gap = 6f;

    private Tip? _tip;
    private RmlElement _hover;
    private RmlElement _focus;
    private RmlElement _source;
    private State _state;
    private float _rested;

    private enum State
    {
        Idle,
        Waiting,
        Measuring, // its size is known once the UI was updated
        Shown,
        Dismissed,
    }

    /// <summary>What is shown; null for nothing.</summary>
    public string? Text { get; private set; }

    public bool IsShown => _state == State.Shown;

    /// <summary>Where it is, in dp.</summary>
    public ToolRect Placement { get; private set; }

    /// <summary>Hides it, until the mouse goes to another element.</summary>
    public void Dismiss()
    {
        Hide();
        _state = _source.IsNull ? State.Idle : State.Dismissed;
    }

    /// <summary>Once a frame.</summary>
    /// <param name="delta">Seconds.</param>
    public void Update(float delta)
    {
        var (hover, focus) = (Find(static c => c.HoverElement), Find(static c => c.FocusElement));
        if (hover != _hover || focus != _focus)
        {
            var hoverChanged = hover != _hover;
            (_hover, _focus) = (hover, focus);
            var source = SourceOf(hover);
            if (source.IsNull && !focus.IsNull && focus.IsPseudoClassSet("focus-visible"))
                source = SourceOf(focus);
            if (source != _source || (hoverChanged && _state == State.Dismissed && source.IsNull))
            {
                Hide();
                (_source, _rested) = (source, 0f);
                _state = source.IsNull ? State.Idle : State.Waiting;
            }
        }

        if (_state == State.Measuring)
        {
            Place();
        }
        else if (_state == State.Waiting)
        {
            _rested += delta;
            if (_rested >= Delay)
                Prepare();
        }
    }

    // Of the dialogs before the tool's own layer, which has no hover while they have the mouse.
    private RmlElement Find(Func<RmlContext, RmlElement> of) => Find(shell.DialogScreen, of) is { IsNull: false } found ? found : Find(shell.Screen, of);

    // The root of a context means that nothing is there.
    private static RmlElement Find(UiScreen? screen, Func<RmlContext, RmlElement> of) =>
        screen is { Visible: true, Context: { IsDisposed: false } context } && of(context) is { IsNull: false } found && !found.OwnerDocument.IsNull ? found : default;

    private static RmlElement SourceOf(RmlElement element)
    {
        if (element.IsNull)
            return default;
        var body = element.OwnerDocument.AsElement();
        for (var e = element; !e.IsNull; e = e.Parent)
        {
            if (e.HasAttribute("data-tooltip"))
                return e;
            if (e == body)
                break;
        }

        return default;
    }

    private void Prepare()
    {
        var text = _source.GetAttribute("data-tooltip");
        _tip ??= shell.Add(new Tip(shell), shell.AddScreen("tooltip", 2));
        if (string.IsNullOrWhiteSpace(text) || _tip.Box is not { IsNull: false } box)
        {
            _state = State.Idle;
            return;
        }

        Text = text;
        box.SetClass("shown", false);
        box.SetInnerRml(ToRml(text));
        _state = State.Measuring;
    }

    private void Place()
    {
        if (_tip?.Box is not { IsNull: false } box)
        {
            _state = State.Idle;
            return;
        }

        var (anchor, size, window) = (shell.RectOf(_source), shell.RectOf(box), shell.WindowSize);
        var top = anchor.Bottom + Gap;
        if (top + size.Height > window.Y - Gap)
            top = anchor.Y - Gap - size.Height;
        var left = Math.Clamp(anchor.X, Gap, MathF.Max(Gap, window.X - size.Width - Gap));
        top = Math.Clamp(top, Gap, MathF.Max(Gap, window.Y - size.Height - Gap));
        box.SetProperty("left", RmlText.Dp(left));
        box.SetProperty("top", RmlText.Dp(top));
        box.SetClass("shown", true);
        Placement = size with { X = left, Y = top };
        _state = State.Shown;
    }

    private void Hide()
    {
        if (Text is null)
            return;
        Text = null;
        _tip?.SetElementClass("tip", "shown", false);
    }

    /// <summary>The first line's title is bold and its shortcut a key; the description and more lines are below.</summary>
    internal static string ToRml(string text)
    {
        var rml = new StringBuilder(text.Length + 96);
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var dash = lines[0].IndexOf(" — ", StringComparison.Ordinal);
        var (title, description) = dash < 0 ? (lines[0], "") : (lines[0][..dash], lines[0][(dash + 3)..]);
        var key = "";
        if (title.EndsWith(')') && title.LastIndexOf(" (", StringComparison.Ordinal) is var open and > 0)
            (title, key) = (title[..open], title[(open + 2)..^1]);

        if (dash < 0 && key.Length == 0)
        {
            Line("tip-line", title);
        }
        else
        {
            rml.Append("<div class=\"tip-head\"><span class=\"tip-title\">").Append(RmlText.Escape(title)).Append("</span>");
            if (key.Length > 0)
                rml.Append("<span class=\"tip-key\">").Append(RmlText.Escape(RmlText.Shortcut(key))).Append("</span>");
            rml.Append("</div>");
            Line("tip-desc", description);
        }

        foreach (var line in lines.AsSpan(1))
            Line("tip-line", line);
        return rml.ToString();

        void Line(string css, string line)
        {
            if (line.Length > 0)
                rml.Append("<div class=\"").Append(css).Append("\">").Append(RmlText.Escape(line)).Append("</div>");
        }
    }

    private sealed class Tip(ToolShell shell) : ToolDocument(shell, ToolShell.Folder + "/tooltip.rml")
    {
        public RmlElement Box => Document is { IsNull: false } document ? document.GetElementById("tip") : default;
    }
}
