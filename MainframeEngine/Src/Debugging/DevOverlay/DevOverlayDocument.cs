using System.Text;

namespace MainframeEngine;

/// <summary>The overlay's single document: its RML is composed from the panels; models are created before it loads.</summary>
internal sealed class DevOverlayDocument : UiOverlay
{
    private readonly DevOverlay _overlay;

    public DevOverlayDocument(DevOverlay overlay)
        : base("DevOverlay", "", DevOverlay.LayerOrder)
    {
        _overlay = overlay;
        Screen.IgnoreUserScale = true; // a developer tool: the player's UI scale is not for it
        View.AutoFocus = false;
        View.Rml = Compose(overlay.Panels);
        Present(overlay.Tree);
    }

    private protected override void OnOpened(SceneTree tree)
    {
        foreach (var panel in _overlay.Panels)
            BindPanel(panel);
    }

    internal void BindPanel(DevOverlayPanel panel)
    {
        panel.Model = CreateModel(panel.ModelName)?
            .Bind("open", panel, static p => p.Expanded, static (p, v) => p.Expanded = v);
        if (panel.Model is not null)
            panel.Bind?.Invoke(panel);
    }

    internal void Recompose()
    {
        View.Rml = Compose(_overlay.Panels);
        View.Reload();
    }

    /// <summary>Ends it at once; nothing of its own closes it.</summary>
    internal void Close()
    {
        Tree?.RemoveOverlay(this);
        Abandon();
    }

    internal static string Compose(IReadOnlyList<DevOverlayPanel> panels)
    {
        var rml = new StringBuilder("""
            <rml><head><title>Developer overlay</title>
            <link type="text/rcss" href="/Assets/UI/widgets/widgets.rcss"/>
            <link type="text/rcss" href="/Assets/UI/dev/overlay.rcss"/></head>
            <body class="dev-overlay"><div id="dev-panel">
            """);
        foreach (var panel in panels)
            rml.Append("<div class=\"dev-section\" data-model=\"").Append(panel.ModelName)
                .Append("\"><div class=\"dev-title\" data-event-click=\"open = !open\">")
                .Append(System.Security.SecurityElement.Escape(panel.Title))
                .Append("</div><div class=\"dev-body\" data-if=\"open\">").Append(panel.Rml).Append("</div></div>");
        rml.Append("</div></body></rml>");
        return rml.ToString();
    }
}
