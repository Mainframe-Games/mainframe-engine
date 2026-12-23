using System.Drawing;
using System.Numerics;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// A screen-space UI layer (Godot's <c>CanvasLayer</c>): one RmlUi context, sized to the framebuffer (or its
/// <see cref="Region"/>), holding the
/// <see cref="UiDocument"/>s below it. Layers draw and receive input by <see cref="Layer"/> — higher layers draw on top
/// and see input first. Typical games use a HUD layer (0), a menu layer (10) and an overlay layer (100).
/// </summary>
/// <remarks>
/// Needs the <see cref="UiServer"/> (registered by <see cref="Engine"/>); without one the layer stays inert. Author
/// sizes in <c>dp</c> so they follow <see cref="ScaleMode"/>; <c>px</c> are always framebuffer pixels.
/// </remarks>
[EditorIcon("stack-2", Family = EditorIconFamily.Ui)]
public class UiLayer : Node, IUiHostNode
{
    private readonly List<UiDocument> _documents = [];
    private bool _inert;

    /// <summary>A layer with nothing on it.</summary>
    public UiLayer() => Screen = new UiScreen { Node = this };

    /// <summary>The layer itself, which entities have without a node.</summary>
    public UiScreen Screen { get; }

    /// <summary>Draw and input order: higher layers draw on top and receive input first.</summary>
    [Export]
    public int Layer
    {
        get => Screen.Layer;
        set => Screen.Layer = value;
    }

    /// <summary>Hidden layers are neither updated, drawn nor given input.</summary>
    [Export]
    public bool Visible
    {
        get => Screen.Visible;
        set => Screen.Visible = value;
    }

    /// <summary>
    /// The window rectangle (framebuffer pixels) the layer is laid out in, drawn into and clipped to, and takes the
    /// mouse from — a split-screen player's view, an editor preview; null (default) is the whole window. Can change every
    /// frame.
    /// </summary>
    public Rectangle? Region
    {
        get => Screen.Region;
        set => Screen.Region = value;
    }

    /// <summary>
    /// How <c>dp</c> maps to pixels: <see cref="UiScaleMode.Project"/> (default) follows the game's UI scale
    /// (<see cref="UiServer.Scaling"/>); the others override it for this layer.
    /// </summary>
    [Export]
    public UiScaleMode ScaleMode
    {
        get => Screen.ScaleMode;
        set => Screen.ScaleMode = value;
    }

    /// <summary>The resolution a <see cref="UiScaleMode.ReferenceResolution"/> layer is authored for (dp).</summary>
    [Export]
    public Vector2 ReferenceResolution
    {
        get => Screen.ReferenceResolution;
        set => Screen.ReferenceResolution = value;
    }

    /// <summary>
    /// Replaces <see cref="UiServer.Scaling"/> for this <see cref="UiScaleMode.Project"/> layer (not serialized): the
    /// editor's UI preview shows a game document at the game project's scale. Null (default) uses the server's.
    /// </summary>
    public UiScaling? Scaling
    {
        get => Screen.Scaling;
        set => Screen.Scaling = value;
    }

    /// <summary>The layer's RmlUi context while it is in a tree with a UI server.</summary>
    public RmlContext? Context => Screen.Context;

    /// <summary>The UI server owning <see cref="Context"/>.</summary>
    public UiServer? Server => Screen.Server;

    /// <summary>The documents below this layer.</summary>
    public IReadOnlyList<UiDocument> Documents => _documents;

    List<UiDocument> IUiHostNode.Documents => _documents;

    IUiContextHost IUiHostNode.Host => Screen;

    /// <summary>True when a visible document below this layer is modal: lower layers and the game get no input.</summary>
    public bool HasModalDocument => Screen.HasModalView;

    /// <summary>
    /// A layer of a scene being edited (<see cref="SceneTree.EditMode"/>, below a sub-viewport rather than the tree's root
    /// viewport) that is not a <see cref="ToolAttribute"/> type is inert: it gets a context, so data models and elements
    /// still work from <see cref="Node.OnReady"/>, but the server never updates, draws or routes input to it. Otherwise a
    /// game HUD would paint over the editor's panels and steal their input.
    /// </summary>
    private bool IsInertInEditor => Tree is { EditMode: true } tree && !IsTool && !ReferenceEquals(GetViewport(), tree.Root);

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        if (Tree?.Servers.Get<UiServer>() is not { } server)
        {
            Log.Warning($"[UI] UiLayer '{Name}' entered a tree without a UiServer; its documents will not load.");
            return;
        }

        Screen.Name = Name;
        _inert = IsInertInEditor;
        server.AddScreen(Screen, _inert);
    }

    protected override void OnExitTree()
    {
        // Children (documents) exit first, but documents re-parented elsewhere or loaded by hand must not keep
        // handles into the context destroyed here.
        foreach (var document in _documents.ToArray())
            document.DetachFromLayer();
        _documents.Clear();

        Server?.RemoveScreen(Screen, _inert);
        _inert = false;
        base.OnExitTree();
    }

    /// <summary>
    /// The dp ratio for this layer laid out at <paramref name="framebuffer"/> pixels (the framebuffer, or its region) with
    /// <paramref name="pixelScale"/> pixels per point, using its server's <see cref="UiServer.Scaling"/> (constant pixel
    /// size outside a tree).
    /// </summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale) => Screen.ComputeDpRatio(framebuffer, pixelScale);

    /// <summary>
    /// The dp ratio with <paramref name="projectScaling"/> as the game's UI scale (<see cref="UiScaleMode.Project"/>) and
    /// <paramref name="userScale"/> as the player's (<see cref="UiServer.UserScale"/>; ignored by <see cref="UiScaleMode.Pixels"/>
    /// layers and with <see cref="IgnoreUserScale"/>).
    /// </summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale, UiScaling projectScaling, float userScale) =>
        Screen.ComputeDpRatio(framebuffer, pixelScale, projectScaling, userScale);

    /// <summary>
    /// The layer keeps its size whatever the player's <see cref="UiServer.UserScale"/> (not serialized): the developer
    /// overlay sets it. Default false.
    /// </summary>
    public bool IgnoreUserScale
    {
        get => Screen.IgnoreUserScale;
        set => Screen.IgnoreUserScale = value;
    }

    /// <summary>The dp ratio with <paramref name="projectScaling"/> as the game's UI scale (<see cref="UiScaleMode.Project"/>), without the player's scale.</summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale, UiScaling projectScaling) => Screen.ComputeDpRatio(framebuffer, pixelScale, projectScaling);
}
