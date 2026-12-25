using System.Numerics;
using MainframeEngine.UI.Rml;
using Silk.NET.Input;
using DrawingColor = System.Drawing.Color;

namespace MainframeEngine;

/// <summary>Where a <see cref="UiPanel3D"/>'s pointer comes from.</summary>
public enum PanelInputMode
{
    /// <summary>No pointer input (a display).</summary>
    None,

    /// <summary>The mouse cursor's ray from the viewport's camera (not while the mouse is raw or captured).</summary>
    Mouse,

    /// <summary>
    /// The screen-centre ray, also while the mouse is raw (first-person games): <see cref="UiPanel3D.ClickAction"/>
    /// presses and releases the left button.
    /// </summary>
    Crosshair,

    /// <summary>Only code drives the pointer: <see cref="UiPanel3D.PushPointer"/>, <see cref="UiPanel3D.PushButton"/> (VR hands, NPCs, tests).</summary>
    Manual,
}

/// <summary>
/// A world-space UI panel (G11.6, ADR 0252/0253): a full RmlUi context with the <see cref="UiDocument"/>s below it,
/// rendered into its own texture before the scene pass and shown on a quad of <see cref="Resolution"/> ×
/// <see cref="PixelSize"/> metres facing +Z (or on <see cref="Mesh"/>, UV 0–1 mapping the panel). Terminals, signs with
/// live content, in-world menus. The scene shows the frame's UI the same frame; the panel casts shadows, picks and sorts
/// like any mesh. Input comes from the mouse ray, a crosshair or code (<see cref="InputMode"/>); clicking a panel focuses
/// it, and keys, text and gamepad navigation then go to it after the screen layers.
/// </summary>
/// <remarks>
/// Needs the <see cref="UiServer"/>. At most <see cref="UiServer.MaxPanelRendersPerFrame"/> panels render per frame,
/// nearest first; the others keep their last image. A panel of a scene being edited renders once after each document
/// load and takes no input. A 1024×640 panel costs about 3.5 MB of texture with mips.
/// </remarks>
[EditorIcon("device-desktop", Family = EditorIconFamily.Ui)]
public class UiPanel3D : GeometryInstance3D, IUiHostNode, IPanelOwner
{
    private readonly List<UiDocument> _documents = [];

    public UiPanel3D() => Panel = new PanelHost(this);

    /// <summary>The panel without the node.</summary>
    internal PanelHost Panel { get; }

    /// <summary>The panel's context and texture size in pixels (each axis at least 1).</summary>
    [Export]
    public Vector2I Resolution
    {
        get => Panel.Resolution;
        set
        {
            Panel.Resolution = value;
            RenderStamp++;
        }
    }

    /// <summary>Panel pixels per RCSS <c>dp</c> (the panel's own UI scale; the player's UI scale does not apply).</summary>
    [Export(Range = "0.25,4,0.05")]
    public float DpScale { get => Panel.DpScale; set => Panel.DpScale = value; }

    /// <summary>Metres per panel pixel: the default quad of a 1024×640 panel is 1.024 × 0.64 m.</summary>
    [Export(Range = "0.0001,0.1,0.0001")]
    public float PixelSize
    {
        get => Panel.PixelSize;
        set
        {
            Panel.PixelSize = value;
            RenderStamp++;
        }
    }

    /// <summary>
    /// Shows the panel on this mesh (its UV 0–1 maps the panel) instead of the quad; null (default) is the quad. Pointer
    /// rays only hit the quad (custom meshes: G11.9).
    /// </summary>
    [Export]
    public Mesh? Mesh { get; set; }

    /// <summary>What the documents are drawn over (sRGB); ignored with <see cref="Transparent"/>.</summary>
    [Export]
    public DrawingColor Background
    {
        get;
        set
        {
            field = value;
            Panel.Background = new Vector4(value.R / 255f, value.G / 255f, value.B / 255f, 1f);
        }
    } = DrawingColor.FromArgb(255, 20, 23, 28);

    /// <summary>The documents' own alpha: an alpha-blended panel with no background (holograms, labels).</summary>
    [Export]
    public bool Transparent
    {
        get => Panel.Transparent;
        set
        {
            Panel.Transparent = value;
            RenderStamp++;
        }
    }

    /// <summary>Lit by the scene's lights like a sign; unshaded (default) like a screen.</summary>
    [Export]
    public bool Shaded
    {
        get => Panel.Shaded;
        set
        {
            Panel.Shaded = value;
            RenderStamp++;
        }
    }

    /// <summary>An unshaded panel's emission multiplier (HDR: above 1 the glow catches it). Shaded panels ignore it.</summary>
    [Export(Range = "0,16,0.01")]
    public float Brightness
    {
        get => Panel.Brightness;
        set
        {
            Panel.Brightness = value;
            RenderStamp++;
        }
    }

    /// <summary>
    /// Divides an unshaded panel's colour by the view's exposure (manual × the world's × auto exposure; ADR 0257), so a
    /// screen keeps its brightness while the camera adapts; the tonemap (ACES) still applies. Off by default (panels are
    /// scene geometry); shaded panels ignore it.
    /// </summary>
    [Export]
    public bool IgnoreExposure { get => Panel.IgnoreExposure; set => Panel.IgnoreExposure = value; }

    /// <summary>
    /// When the panel renders: <see cref="SubViewportUpdateMode.Always"/> (every frame it is within
    /// <see cref="MaxUpdateDistance"/> and in the camera's view), <see cref="SubViewportUpdateMode.Once"/> (on the next
    /// frame, then <see cref="SubViewportUpdateMode.Disabled"/>), or never. A panel the pointer is on, or that has focus,
    /// renders every frame whatever the mode.
    /// </summary>
    [Export]
    public SubViewportUpdateMode UpdateMode { get => Panel.UpdateMode; set => Panel.UpdateMode = value; }

    /// <summary>Beyond this distance from the camera an <see cref="SubViewportUpdateMode.Always"/> panel keeps its last image; 0 = no limit.</summary>
    [Export(Range = "0,10000,0.1")]
    public float MaxUpdateDistance { get => Panel.MaxUpdateDistance; set => Panel.MaxUpdateDistance = value; }

    /// <summary>Where the pointer comes from (default the mouse cursor's ray).</summary>
    [Export]
    public PanelInputMode InputMode { get => Panel.InputMode; set => Panel.InputMode = value; }

    /// <summary>The farthest a mouse or crosshair ray reaches the panel from the camera (metres).</summary>
    [Export(Range = "0,10000,0.1")]
    public float MaxInteractDistance { get => Panel.MaxInteractDistance; set => Panel.MaxInteractDistance = value; }

    /// <summary>A physics ray from the camera must not hit anything before the panel (the panel's own body excepted).</summary>
    [Export]
    public bool RequireLineOfSight { get => Panel.RequireLineOfSight; set => Panel.RequireLineOfSight = value; }

    /// <summary>In <see cref="PanelInputMode.Crosshair"/> mode, the input action that presses and releases the left button.</summary>
    [Export]
    public string ClickAction { get => Panel.ClickAction; set => Panel.ClickAction = value; }

    /// <summary>The pointer moved onto the panel.</summary>
    [Signal]
    public event Action? PointerEntered;

    /// <summary>The pointer left the panel.</summary>
    [Signal]
    public event Action? PointerExited;

    /// <summary>The panel gained (true) or lost (false) keyboard focus.</summary>
    [Signal]
    public event Action<bool>? FocusChanged;

    /// <summary>The panel's RmlUi context while it is in a tree with a UI server.</summary>
    public RmlContext? Context => Panel.Context;

    /// <summary>The UI server owning <see cref="Context"/>.</summary>
    public UiServer? Server => Panel.Server;

    /// <summary>The documents below this panel.</summary>
    public IReadOnlyList<UiDocument> Documents => _documents;

    /// <summary>Keys, text and gamepad navigation go to the panel (after the screen layers).</summary>
    public bool HasFocus => Panel.HasFocus;

    /// <summary>A pointer (mouse, crosshair or manual) is on the panel.</summary>
    public bool HasPointer => Panel.HasPointer;

    /// <summary>The pointer's last panel pixel (top-left origin), while <see cref="HasPointer"/>.</summary>
    public Vector2 PointerPosition => Panel.PointerPosition;

    /// <summary>Times the panel's context was rendered (headless too).</summary>
    public int RenderCount => Panel.Target.Renders;

    /// <summary>The panel's texture (sampled by its material; null before the panel first draws).</summary>
    public Texture2D? Texture => Panel.Texture;

    List<UiDocument> IUiHostNode.Documents => _documents;

    IUiContextHost IUiHostNode.Host => Panel;

    Transform3D IPanelOwner.Place => GlobalTransform;

    bool IPanelOwner.IsVisible => IsVisibleInTree();

    SceneViewport? IPanelOwner.Viewport => GetViewport();

    bool IPanelOwner.IsBlocked(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
    {
        var body = Parent;
        while (body is not (null or CollisionObject3D))
            body = body.Parent;
        return space.RayCast(from, to, out _, CollisionLayers.All, body as CollisionObject3D, hitFromInside: false);
    }

    void IPanelOwner.PointerChanged()
    {
        if (HasPointer)
            PointerEntered?.Invoke();
        else
            PointerExited?.Invoke();
    }

    void IPanelOwner.FocusChanged() => FocusChanged?.Invoke(HasFocus);

    /// <summary>Gives the panel keyboard focus (the previous panel loses it).</summary>
    public void GrabFocus() => Server?.SetPanelFocus(Panel);

    /// <summary>Releases the keyboard focus if the panel has it.</summary>
    public void ReleaseFocus()
    {
        if (HasFocus)
            Server!.SetPanelFocus(null);
    }

    /// <summary>
    /// The panel pixel (top-left origin) where a world ray hits the front of the panel, and the distance along the ray in
    /// metres; false when it misses or hits from behind. The default quad maps across its face; a custom <see cref="Mesh"/>
    /// maps through its UVs (0–1 covers the panel) at the nearest front-facing triangle the ray crosses (G11.9).
    /// </summary>
    public bool TryRayToPixel(Vector3 origin, Vector3 direction, out Vector2 pixel, out float distance) =>
        Panel.TryRayToPlane(origin, direction, bounded: true, out pixel, out distance);

    /// <summary>
    /// Moves the panel's pointer along a world ray (<see cref="PanelInputMode.Manual"/>; works in any mode): onto the
    /// pixel the ray hits, or off the panel when it misses. A held button keeps the pointer on the panel's plane.
    /// </summary>
    public void PushPointer(Vector3 origin, Vector3 direction) => Server?.PushPanelPointer(Panel, origin, direction);

    /// <summary>Presses or releases a mouse button at the pointer (a press focuses the panel).</summary>
    public void PushButton(MouseButton button, bool pressed) => Server?.PushPanelButton(Panel, button, pressed);

    /// <summary>Scrolls at the pointer (RmlUi's wheel units: +Y scrolls down).</summary>
    public void PushWheel(Vector2 delta) => Server?.PushPanelWheel(Panel, delta);

    /// <summary>The quad's size in metres.</summary>
    public Vector2 QuadSize => Panel.QuadSize;

    // ── Tree ─────────────────────────────────────────────────────────────────────────────────────────────────

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        if (Tree?.Servers.Get<UiServer>() is not { } server)
        {
            Log.Warning($"[UI] UiPanel3D '{Name}' entered a tree without a UiServer; its documents will not load.");
            return;
        }

        Panel.Open(server, editor: Tree is { EditMode: true } tree && !IsTool && !ReferenceEquals(GetViewport(), tree.Root));
    }

    protected override void OnExitTree()
    {
        foreach (var document in _documents.ToArray())
            document.DetachFromLayer();
        _documents.Clear();
        Panel.Close();
        base.OnExitTree();
    }

    // ── Rendering ────────────────────────────────────────────────────────────────────────────────────────────

    internal override Mesh? GetRenderMesh()
    {
        Panel.ApplyExposure(RenderServer);
        return Mesh ?? Panel.Quad;
    }

    /// <summary>The emission energy an unshaded panel draws with now: <see cref="Brightness"/>, ÷ the exposure with <see cref="IgnoreExposure"/>.</summary>
    internal float EmissionEnergy => Panel.EmissionEnergy;

    internal override Material GetRenderMaterial(Mesh mesh, int surface) => MaterialOverride ?? Panel.Material;
}
