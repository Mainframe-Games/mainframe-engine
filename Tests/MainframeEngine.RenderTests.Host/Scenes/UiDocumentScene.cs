namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// A UI-only scene (no camera, so the frame behind the UI is the tonemapped clear colour): one page
/// of an entity. Used for the effects (clip masks, transforms, filters, gradients), text and widget goldens.
/// </summary>
public sealed class UiDocumentScene(HostOptions host, string source) : RenderTestGame(host)
{
    protected override void LoadScene()
    {
        var layer = new UiLayer { Name = "Ui" };
        layer.AddChild(new UiDocument { Name = "Document", Source = source, AutoFocus = false });
        Show(layer);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}
