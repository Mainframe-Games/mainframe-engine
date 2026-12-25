using System.Globalization;
using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>Something in a <see cref="PopupMenu"/>.</summary>
/// <param name="Label">What it is called.</param>
/// <param name="Command">What choosing it does; null for nothing.</param>
/// <param name="Shortcut">The keys that do the same, with Ctrl also for macOS.</param>
/// <param name="Enabled">False shows it, but it cannot be chosen.</param>
/// <param name="Css">Classes of its own.</param>
/// <param name="Icon">The name of an icon, or all its classes when there is a space in it.</param>
internal sealed record MenuItem(string Label, string? Command, string? Shortcut = null, bool Enabled = true, string? Css = null, string? Icon = null)
{
    public static readonly MenuItem Separator = new("", null) { IsSeparator = true };

    public static MenuItem Header(string label) => new(label, null) { IsHeader = true };

    public bool IsSeparator { get; private init; }

    public bool IsHeader { get; private init; }

    /// <summary>What it does, or why it cannot be chosen.</summary>
    public string? Tooltip { get; init; }
}

/// <summary>A menu over everything of the tool. A click on an item does it; one anywhere else, or Escape, closes the menu.</summary>
internal sealed class PopupMenu : ToolDocument
{
    // As in dialogs.rcss.
    private const float ItemHeight = 24f, Border = 10f, LikelyWidth = 260f;

    private Action<string>? _onCommand;
    private Action? _onClose;

    public PopupMenu(ToolShell shell)
        : base(shell, ToolShell.Folder + "/popup_menu.rml") => Visible = false;

    /// <summary>What it shows.</summary>
    public IReadOnlyList<MenuItem> Items { get; private set; } = [];

    /// <summary>Shows a menu, inside the window.</summary>
    /// <param name="items">What is in it.</param>
    /// <param name="x">Its left in dp, or its right with <paramref name="alignRight"/>.</param>
    /// <param name="y">Its top.</param>
    /// <param name="onCommand">Does what was chosen; <see cref="ToolShell.Execute"/> without.</param>
    /// <param name="onClose">It is gone, whether something was chosen or not.</param>
    /// <param name="alignRight">For a button at the right of the window.</param>
    public void Show(IReadOnlyList<MenuItem> items, float x, float y, Action<string>? onCommand = null, Action? onClose = null, bool alignRight = false)
    {
        Close(); // the one before, whose owner hears of it
        (Items, _onCommand, _onClose) = (items, onCommand, onClose);
        Visible = true;
        if (Document.IsNull || Document.GetElementById("menu") is not { IsNull: false } menu)
            return;
        menu.SetInnerRml(ToRml(items));

        var window = Shell.WindowSize;
        var height = (items.Count * ItemHeight) + Border;
        menu.SetProperty("top", RmlText.Dp(y + height > window.Y ? MathF.Max(0f, window.Y - height) : y));
        menu.RemoveProperty(alignRight ? "left" : "right");
        if (alignRight)
            menu.SetProperty("right", RmlText.Dp(MathF.Max(0f, window.X - x)));
        else
            menu.SetProperty("left", RmlText.Dp(MathF.Max(0f, MathF.Min(x, window.X - LikelyWidth))));
    }

    private static string ToRml(IReadOnlyList<MenuItem> items)
    {
        var rml = new StringBuilder();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsSeparator)
            {
                rml.Append("<div class=\"menu-separator\"></div>");
                continue;
            }

            if (item.IsHeader)
            {
                rml.Append("<div class=\"menu-header\">").Append(RmlText.Escape(item.Label)).Append("</div>");
                continue;
            }

            rml.Append("<div class=\"menu-item").Append(item.Enabled ? "" : " disabled");
            if (item.Css is { } css)
                rml.Append(' ').Append(css);
            rml.Append(CultureInfo.InvariantCulture, $"\" data-index=\"{i}\"");
            if (item.Tooltip is { Length: > 0 } tooltip)
                rml.Append(" data-tooltip=\"").Append(RmlText.Escape(tooltip)).Append('"');
            rml.Append("><span class=\"").Append(item.Icon is { Length: > 0 } icon ? RmlText.IconClasses(icon) + " menu-icon" : "menu-icon none");
            rml.Append("\"></span><span class=\"menu-label\">").Append(RmlText.Escape(item.Label)).Append("</span>");
            if (item.Shortcut is { } shortcut)
                rml.Append("<span class=\"menu-shortcut\">").Append(RmlText.Escape(RmlText.Shortcut(shortcut))).Append("</span>");
            rml.Append("</div>");
        }

        return rml.ToString();
    }

    public void Close()
    {
        if (!Visible)
            return;
        HideAndReleaseFocus();
        var onClose = _onClose;
        (_onClose, _onCommand) = (null, null);
        onClose?.Invoke();
    }

    /// <summary>Does what an item stands for, as a click on it does. False when it cannot be chosen.</summary>
    public bool Choose(int index)
    {
        if ((uint)index >= (uint)Items.Count || Items[index] is not { Enabled: true, Command: { } command })
            return false;
        var handler = _onCommand ?? Shell.Execute;
        Close();
        handler(command);
        return true;
    }

    /// <summary>As <see cref="Choose(int)"/>, by what the item does.</summary>
    public bool Choose(string command)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Command == command)
                return Choose(i);
        }

        return false;
    }

    protected override void OnClick(RmlEvent e)
    {
        if (FindAttribute(e.Target, "data-index") is { } index)
            Choose(int.Parse(index, CultureInfo.InvariantCulture)); // nothing for a disabled one, and the menu stays
        else if (e.Target.Id != "menu" && e.Target.Parent is not { IsNull: false, Id: "menu" })
            Close();
    }
}
