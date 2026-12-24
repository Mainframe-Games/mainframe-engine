using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// An owner of one RmlUi context and the <see cref="UiView"/>s in it (G11.5): a <see cref="UiScreen"/> or a world-space <see cref="Ecs.UiPanel"/>. Data model
/// names are unique per host.
/// </summary>
internal interface IUiContextHost
{
    /// <summary>The host's context while the UI server has it.</summary>
    RmlContext? Context { get; }

    /// <summary>The UI server owning <see cref="Context"/>.</summary>
    UiServer? Server { get; }

    /// <summary>What it is called in the log.</summary>
    string Name { get; }

    /// <summary>The documents on it, in the order they came.</summary>
    List<UiView> Views { get; }

    /// <summary>One of <see cref="Views"/> loaded or reloaded (panels in the editor render again).</summary>
    void OnLoaded(UiView view);
}
