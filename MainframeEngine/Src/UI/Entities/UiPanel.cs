using System.Numerics;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.Ecs;

/// <summary>
/// On an entity with a <see cref="UiPage"/> and a <see cref="LocalTransform"/>: the document is on a screen in the 3D world instead of over the game
/// (docs/ui/ui-of-entities.md#panels). The entity gets a <see cref="MeshInstance"/> that shows it: a quad facing +Z, or the mesh of the
/// <see cref="MeshInstance"/> it has, whose texture coordinates from 0 to 1 are the panel. <see cref="UiPage.Layer"/>, <see cref="UiPage.Modal"/> and the scale of the page mean
/// nothing here.
/// </summary>
/// <param name="resolution">The size of the page in pixels.</param>
[Component]
public struct UiPanel(Vector2I resolution)
{
    /// <summary>The size of the page in pixels.</summary>
    public Vector2I Resolution = resolution;

    /// <summary>Panel pixels per RCSS <c>dp</c> (the panel's own UI scale; the player's UI scale does not apply).</summary>
    public float DpScale = 1f;

    /// <summary>Metres per panel pixel: the default quad of a 1024×640 panel is 1.024 × 0.64 m.</summary>
    public float PixelSize = 0.001f;

    /// <summary>What the document is drawn over (sRGB), unless the panel is <see cref="Transparent"/>.</summary>
    public Color Background = new(20 / 255f, 23 / 255f, 28 / 255f);

    /// <summary>The documents' own alpha: an alpha-blended panel with no background (holograms, labels).</summary>
    public bool Transparent;

    /// <summary>Lit by the scene's lights like a sign; unshaded (default) like a screen.</summary>
    public bool Shaded;

    /// <summary>An unshaded panel's emission multiplier (HDR: above 1 the glow catches it). Shaded panels ignore it.</summary>
    public float Brightness = 1f;

    /// <summary>
    /// Divides an unshaded panel's colour by the view's exposure (manual × the world's × auto exposure; ADR 0257), so a
    /// screen keeps its brightness while the camera adapts; the tonemap (ACES) still applies. Off by default (panels are
    /// scene geometry); shaded panels ignore it.
    /// </summary>
    public bool IgnoreExposure;

    /// <summary>
    /// When it is drawn again: every frame while it is near and in view, or <see cref="SubViewportUpdateMode.Once"/>, which turns into
    /// <see cref="SubViewportUpdateMode.Disabled"/> then. One that is pointed at or in focus always is.
    /// </summary>
    public SubViewportUpdateMode UpdateMode;

    /// <summary>Beyond this distance from the camera an <see cref="SubViewportUpdateMode.Always"/> panel keeps its last image; 0 = no limit.</summary>
    public float MaxUpdateDistance = 30f;

    /// <summary>What points at it: the mouse, or the middle of the screen in a first-person game.</summary>
    public PanelInputMode InputMode = PanelInputMode.Mouse;

    /// <summary>The farthest a mouse or crosshair ray reaches the panel from the camera (metres).</summary>
    public float MaxInteractDistance = 4f;

    /// <summary>Whether a body in between, other than the one the panel is on, keeps the pointer off.</summary>
    public bool RequireLineOfSight = true;

    /// <summary>In <see cref="PanelInputMode.Crosshair"/> mode, the input action that presses and releases the left button.</summary>
    public StringName ClickAction = "ui_accept";

    /// <summary>1024 by 640 pixels.</summary>
    public UiPanel()
        : this(new Vector2I(1024, 640))
    {
    }
}

/// <summary>The panel of an entity.</summary>
internal sealed class EntityPanel
{
    private readonly SceneTree _tree;
    private readonly World _world;
    private readonly ResourceHandle<Mesh> _quad;
    private readonly ResourceHandle<Material> _material;
    private SubViewportUpdateMode _mode; // of the component, as last seen
    private bool _dressed;

    public EntityPanel(SceneTree tree, World world, Entity entity, string name)
    {
        (_tree, _world, Entity, Name) = (tree, world, entity, name);
        Host = new PanelHost(this);
        _quad = ResourceHandle.Of<Mesh>(Host.Quad);
        _material = ResourceHandle.Of<Material>(Host.Material);
    }

    public PanelHost Host { get; }

    public Entity Entity { get; }

    public string Name { get; }

    /// <summary>Where it is; the panel faces +Z.</summary>
    public Transform3D Place => EntityPlace.TryPlace(_world, Entity, _tree.Root.World3D.OriginCell, out var place) ? place : Transform3D.Identity;

    public bool IsVisible => _world.TryGet<MeshInstance>(Entity, out var mesh) && mesh.Visible;

    /// <summary>The viewport whose camera and pointer it is seen and used with.</summary>
    public SceneViewport Viewport => _tree.Root;

    /// <summary>What it is shown on instead of a quad.</summary>
    public Mesh? Mesh => _world.TryGet<MeshInstance>(Entity, out var mesh) && mesh.Mesh != _quad ? mesh.Mesh.Value : null;

    /// <summary>Whether a body stands between two points, other than the panel's own.</summary>
    public bool IsBlocked(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to) => EntityPlace.IsBlocked(_world, Entity, space, from, to, CollisionLayers.All);

    /// <summary>Takes over what the component says.</summary>
    public void Set(ref UiPanel panel)
    {
        Host.Resolution = panel.Resolution;
        Host.DpScale = panel.DpScale;
        Host.PixelSize = panel.PixelSize;
        Host.Background = new Vector4(panel.Background.R, panel.Background.G, panel.Background.B, 1f);
        Host.Transparent = panel.Transparent;
        Host.Shaded = panel.Shaded;
        Host.Brightness = panel.Brightness;
        Host.IgnoreExposure = panel.IgnoreExposure;
        Host.MaxUpdateDistance = panel.MaxUpdateDistance;
        Host.InputMode = panel.InputMode;
        Host.MaxInteractDistance = panel.MaxInteractDistance;
        Host.RequireLineOfSight = panel.RequireLineOfSight;
        Host.ClickAction = panel.ClickAction.Value;
        if (_mode != panel.UpdateMode)
            Host.UpdateMode = panel.UpdateMode; // changed by a system
        else
            panel.UpdateMode = Host.UpdateMode; // changed by the server, which has drawn it once
        _mode = panel.UpdateMode;
        Host.ApplyExposure(_tree.Servers.Get<RenderServer>());
    }

    /// <summary>Has the entity show the panel. Adds a component, so not while the world is gone through.</summary>
    public void Dress()
    {
        if (!_world.Has<MeshInstance>(Entity))
            _world.Add(Entity, new MeshInstance(_quad, _material));
        else if (!_dressed)
        {
            ref var mesh = ref _world.Get<MeshInstance>(Entity);
            mesh.Mesh = mesh.Mesh == default ? _quad : mesh.Mesh;
            mesh.Material = mesh.Material == default ? _material : mesh.Material;
        }

        _dressed = true;
    }

    /// <summary>Takes back what <see cref="Dress"/> gave.</summary>
    public void Close()
    {
        if (_world.IsAlive(Entity) && _world.TryGet<MeshInstance>(Entity, out var mesh))
        {
            if (mesh.Mesh == _quad)
                _world.Remove<MeshInstance>(Entity);
            else if (mesh.Material == _material)
                _world.Get<MeshInstance>(Entity).Material = default;
        }

        ResourceHandle.Release<Mesh>(Host.Quad);
        ResourceHandle.Release<Material>(Host.Material);
        Host.Close();
    }
}
