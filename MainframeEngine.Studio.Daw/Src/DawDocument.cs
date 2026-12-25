using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>One of the window's documents: its bar, the song, the synth and the effects.</summary>
/// <param name="daw">The window.</param>
/// <param name="file">Its name in <c>Assets/</c>.</param>
internal abstract class DawDocument(DawWindow daw, string file) : ToolDocument(daw, $"{DawWindow.AssetFolder}/{file}")
{
    public DawWindow Daw { get; } = daw;

    protected bool IsLoaded => View.IsLoaded;

    /// <summary>Loads it if it is not yet. False while there is no UI.</summary>
    protected bool EnsureLoaded() => !Document.IsNull;

    /// <summary>Under an element, in dp: where its menu goes.</summary>
    protected (float X, float Y) Below(RmlElement element)
    {
        var rect = Daw.RectOf(element);
        return (rect.X, rect.Bottom + 2f);
    }

    /// <summary>Does something that a song can refuse, and says so if it does.</summary>
    protected void Guard(string what, Action action) => Daw.Guard(what, action);
}
