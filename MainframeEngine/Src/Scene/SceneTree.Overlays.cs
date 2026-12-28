namespace MainframeEngine;

/// <content>What the engine shows over the game (<see cref="UiOverlay"/>).</content>
public sealed partial class SceneTree
{
    private UiOverlay[] _overlays = []; // replaced and never changed, since one may open or close another

    internal void AddOverlay(UiOverlay overlay)
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        _overlays = [.. _overlays, overlay];
    }

    internal void RemoveOverlay(UiOverlay overlay) => _overlays = Array.FindAll(_overlays, other => !ReferenceEquals(other, overlay));

    /// <summary>The overlay of a type that is shown, or null.</summary>
    internal T? Overlay<T>() where T : UiOverlay
    {
        foreach (var overlay in _overlays)
        {
            if (overlay is T found)
                return found;
        }

        return null;
    }

    private void ProcessOverlays(double delta)
    {
        foreach (var overlay in _overlays)
        {
            if (!overlay.IsOpen)
                continue;
            RenderLane.Join();
            overlay.Process(delta);
        }
    }

    // The newest first.
    private bool PushInputToOverlays(InputEvent inputEvent)
    {
        var overlays = _overlays;
        for (var i = overlays.Length - 1; i >= 0; i--)
        {
            if (!overlays[i].IsOpen)
                continue;
            RenderLane.Join();
            if (overlays[i].HandleInput(inputEvent))
                return true;
        }

        return false;
    }

    private void RetranslateOverlays()
    {
        foreach (var overlay in _overlays)
            overlay.Retranslate();
    }

    private void CloseOverlays()
    {
        var overlays = _overlays;
        _overlays = [];
        foreach (var overlay in overlays)
            overlay.Abandon();
    }
}
