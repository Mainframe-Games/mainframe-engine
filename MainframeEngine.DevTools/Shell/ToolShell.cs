using System.Numerics;
using System.Reflection;
using MainframeEngine.UI.Rml;
using Silk.NET.Input;

namespace MainframeEngine.DevTools;

/// <summary>The modifier keys that are down.</summary>
[Flags]
internal enum ToolModifiers
{
    None = 0,

    /// <summary>Ctrl, or Cmd.</summary>
    Command = 1,

    Shift = 2,

    Alt = 4,
}

/// <summary>
/// What a developer tool with a window of its own is built on (docs/tools/tool-shell.md): its own document, further <see cref="ToolDocument"/>s, and what they share, which are popup
/// menus, tooltips, messages and the file picker. Edit mode is one, and so is Studio's DAW.
/// </summary>
internal abstract class ToolShell : UiOverlay
{
    /// <summary>The folder of what the shell embeds: <c>theme.rcss</c>, <c>icons.rcss</c> and its dialogs.</summary>
    public const string Folder = "mf-tools";

    /// <summary>How many layers one takes, from its own up.</summary>
    public const int Layers = 3;

    private readonly Assembly _assembly;
    private readonly string _folder;
    private readonly List<UiScreen> _screens = [];
    private readonly List<ToolDocument> _documents = [];
    private readonly List<ToolView> _views = [];
    private UiScreen? _dialogs;
    private PopupMenu? _popup;
    private bool _isCommandLeft, _isCommandRight, _isShiftLeft, _isShiftRight, _isAltLeft, _isAltRight;

    /// <param name="name">What it is called in the log.</param>
    /// <param name="source">Its document, in the folder.</param>
    /// <param name="folder">The folder of what its own assembly embeds.</param>
    /// <param name="layer">The lowest of its <see cref="Layers"/>.</param>
    protected ToolShell(string name, string source, string folder, int layer)
        : base(name, source, layer)
    {
        (_assembly, _folder) = (GetType().Assembly, folder);
        Screen.IgnoreUserScale = true; // a developer tool: the player's UI scale is not for it
        View.AutoFocus = false;
    }

    /// <summary>Menus at the mouse or under a button.</summary>
    public PopupMenu Popup => _popup ??= Add(new PopupMenu(this), Dialogs);

    /// <summary>Messages and questions.</summary>
    public MessageDialog Message => field ??= Add(new MessageDialog(this), Dialogs);

    /// <summary>Chooses a file or a folder.</summary>
    public FilePicker Files => field ??= Add(new FilePicker(this), Dialogs);

    /// <summary>Shows the <c>data-tooltip</c> of what the mouse rests on.</summary>
    public ToolTips Tips => field ??= new ToolTips(this);

    /// <summary>A menu or a dialog is open: keys and clicks are for that.</summary>
    public bool IsDialogOpen
    {
        get
        {
            foreach (var document in _documents)
            {
                if (document.Visible && ReferenceEquals(document.View.Host, _dialogs))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Pixels per dp.</summary>
    public float PixelScale => Screen.Context is { IsDisposed: false } context ? MathF.Max(context.DensityIndependentPixelRatio, 0.01f) : 1f;

    /// <summary>The window in dp.</summary>
    public Vector2 WindowSize => Screen.Context is { IsDisposed: false } context ? new Vector2(context.Width, context.Height) / PixelScale : default;

    /// <summary>The modifier keys that are down.</summary>
    public ToolModifiers Modifiers =>
        (_isCommandLeft || _isCommandRight ? ToolModifiers.Command : 0) | (_isShiftLeft || _isShiftRight ? ToolModifiers.Shift : 0) | (_isAltLeft || _isAltRight ? ToolModifiers.Alt : 0);

    /// <summary>The layer of menus and dialogs; null before the first of them.</summary>
    internal UiScreen? DialogScreen => _dialogs;

    // Made with the first of them: a tool without needs none.
    private UiScreen Dialogs => _dialogs ??= AddScreen("dialogs", 1);

    /// <summary>Where the mouse is in dp, for an event of a device.</summary>
    public Vector2 ToDp(Vector2 position) => position * ((Tree?.Root.PointScale ?? 1f) / PixelScale);

    /// <summary>Where the mouse is in dp, for an event of a document.</summary>
    public (float X, float Y) MouseOf(RmlEvent e) => ((float)e.GetParameter("mouse_x", 0.0) / PixelScale, (float)e.GetParameter("mouse_y", 0.0) / PixelScale);

    /// <summary>Where an element is, in dp.</summary>
    public ToolRect RectOf(RmlElement element)
    {
        if (element.IsNull)
            return default;
        var (bounds, scale) = (element.Bounds, PixelScale);
        return new ToolRect(bounds.X / scale, bounds.Y / scale, bounds.Width / scale, bounds.Height / scale);
    }

    /// <summary>Does what an element with <c>data-command</c> or an item of a menu stands for.</summary>
    public virtual void Execute(string command) => Log.Warning($"[Tools] {Screen.Name} has no command '{command}'.");

    /// <summary>Shows a document in it, on the tool's own layer unless another is given.</summary>
    protected internal T Add<T>(T document, UiScreen? screen = null) where T : ToolDocument
    {
        _documents.Add(document);
        document.Open(screen ?? Screen);
        return document;
    }

    /// <summary>A picture that the tool draws itself, which its documents show as <c>engine://name</c>. It goes with the tool.</summary>
    protected internal ToolView AddView(string name)
    {
        var view = new ToolView(this, name);
        _views.Add(view);
        return view;
    }

    /// <summary>Another layer of it.</summary>
    /// <param name="name">For the log.</param>
    /// <param name="above">How far over its own.</param>
    internal UiScreen AddScreen(string name, int above)
    {
        var screen = new UiScreen { Name = $"{Screen.Name} {name}", Layer = Screen.Layer + above, ScaleMode = Screen.ScaleMode, IgnoreUserScale = true };
        Tree?.Servers.Get<UiServer>()?.AddScreen(screen);
        _screens.Add(screen);
        return screen;
    }

    private protected sealed override void OnOpened(SceneTree tree)
    {
        if (tree.Servers.Get<UiServer>() is { } ui)
        {
            ui.Files.AddEmbedded(Folder, typeof(ToolShell).Assembly);
            ui.Files.AddEmbedded(_folder, _assembly);
        }

        tree.WindowFocusChanged += OnFocusChanged;
        OnOpened();
    }

    private protected override void OnClosed(SceneTree tree) => tree.WindowFocusChanged -= OnFocusChanged;

    /// <summary>It is on the screen, and its document is not loaded yet: the time for data models and more documents.</summary>
    protected abstract void OnOpened();

    private protected override void Release()
    {
        foreach (var view in _views)
            view.Release();
        _views.Clear();
        foreach (var document in _documents)
            document.View.Detach();
        _documents.Clear();
        foreach (var screen in _screens)
            screen.Server?.RemoveScreen(screen);
        _screens.Clear();
        base.Release();
    }

    private void OnFocusChanged(bool focused) =>
        _isCommandLeft = _isCommandRight = _isShiftLeft = _isShiftRight = _isAltLeft = _isAltRight = false; // nobody says when they are let go of now

    internal override void Process(double delta) => Tips.Update((float)delta);

    /// <summary>Has to see every event first. True when it took it.</summary>
    internal override bool HandleInput(InputEvent inputEvent)
    {
        switch (inputEvent)
        {
            case InputEventKey { Key: Key.ControlLeft or Key.SuperLeft } key:
                _isCommandLeft = key.Pressed;
                break;
            case InputEventKey { Key: Key.ControlRight or Key.SuperRight } key:
                _isCommandRight = key.Pressed;
                break;
            case InputEventKey { Key: Key.ShiftLeft } key:
                _isShiftLeft = key.Pressed;
                break;
            case InputEventKey { Key: Key.ShiftRight } key:
                _isShiftRight = key.Pressed;
                break;
            case InputEventKey { Key: Key.AltLeft } key:
                _isAltLeft = key.Pressed;
                break;
            case InputEventKey { Key: Key.AltRight } key:
                _isAltRight = key.Pressed;
                break;
        }

        if (inputEvent is InputEventKey { Pressed: true } or InputEventMouseButton { Pressed: true } or InputEventMouseWheel)
            Tips.Dismiss();
        if (_popup is not { Visible: true } menu || inputEvent is not InputEventKey { Pressed: true, Key: Key.Escape })
            return false;
        menu.Close(); // it has no focus, so it does not hear of the key itself
        return true;
    }
}
