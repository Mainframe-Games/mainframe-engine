using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// A document of the engine's own over the game, which needs neither nodes nor entities: the <see cref="SettingsMenu"/>, the <see cref="LoadingScreen"/> and the
/// <see cref="CrashPrompt"/>. It goes on while the tree is paused, and sees input before the game's UI and the game. Main thread only.
/// </summary>
public abstract class UiOverlay
{
    private bool _closed;

    private protected UiOverlay(string name, string source, int layer)
    {
        Screen = new UiScreen { Name = name, Layer = layer };
        View = new UiView { Name = name, Source = source };
    }

    /// <summary>The layer it is on: its order, its scale.</summary>
    public UiScreen Screen { get; }

    /// <summary>Its document.</summary>
    public UiView View { get; }

    /// <summary>The tree it is shown in; null before and after.</summary>
    public SceneTree? Tree { get; private set; }

    /// <summary>It is shown.</summary>
    public bool IsOpen => Tree is not null && !_closed;

    /// <summary>Raised once, when it closes.</summary>
    public event Action? Closed;

    private protected void Present(SceneTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (Tree is not null || _closed)
            throw new InvalidOperationException($"The {Screen.Name} was already shown.");
        Tree = tree;
        tree.Servers.Get<UiServer>()?.AddScreen(Screen);
        View.Attach(Screen);
        tree.AddOverlay(this);
        OnOpened(tree);
    }

    /// <summary>Its data model; null without a UI server.</summary>
    private protected RmlDataModel? CreateModel(string name) => Screen.Context is null ? null : View.CreateDataModel(name);

    /// <summary>Ends it. Its document goes when no event of it can be running any more.</summary>
    private protected void End()
    {
        if (!IsOpen)
            return;
        _closed = true;
        var tree = Tree!;
        tree.RemoveOverlay(this);
        OnClosed(tree);
        Closed?.Invoke();
        tree.CallDeferred(Release);
    }

    /// <summary>The tree shuts down.</summary>
    internal void Abandon()
    {
        if (!_closed)
            OnClosed(Tree!);
        _closed = true;
        Release();
    }

    /// <summary>Its document and its layer go. Nothing happens when it was never shown.</summary>
    private protected virtual void Release()
    {
        if (Tree is null)
            return;
        View.Detach();
        Screen.Server?.RemoveScreen(Screen);
        Tree = null;
    }

    private protected abstract void OnOpened(SceneTree tree);

    /// <summary>Once, however it ends.</summary>
    private protected virtual void OnClosed(SceneTree tree)
    {
    }

    /// <summary>Every frame, also while the tree is paused.</summary>
    internal virtual void Process(double delta)
    {
    }

    /// <summary>An event before the UI and the game get it; true when they must not.</summary>
    internal virtual bool HandleInput(InputEvent inputEvent) => false;

    /// <summary>The language is another one now.</summary>
    internal virtual void Retranslate()
    {
    }
}
