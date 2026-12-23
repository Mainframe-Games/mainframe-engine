using System.Numerics;
using MainframeEngine.UI.Rml;
using DrawingColor = System.Drawing.Color;

namespace MainframeEngine;

/// <summary>What a <see cref="PanelHost"/> asks of the node or the entity it belongs to.</summary>
internal interface IPanelOwner
{
    string Name { get; }

    /// <summary>Where it is; the panel faces +Z.</summary>
    Transform3D Place { get; }

    bool IsVisible { get; }

    /// <summary>The viewport whose camera and pointer it is seen and used with.</summary>
    SceneViewport? Viewport { get; }

    /// <summary>What it is shown on instead of a quad.</summary>
    Mesh? Mesh { get; }

    /// <summary>Whether a body stands between two points, other than the panel's own.</summary>
    bool IsBlocked(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to);

    /// <summary><see cref="PanelHost.HasPointer"/> changed.</summary>
    void PointerChanged();

    /// <summary><see cref="PanelHost.HasFocus"/> changed.</summary>
    void FocusChanged();
}

/// <summary>
/// A panel in the 3D world without the node (ADR 0252): the RmlUi context, the texture it is drawn into, the quad and the material that show it, and the pointer on it.
/// <see cref="UiPanel3D"/> has one, and so does a page with a <see cref="Ecs.UiPanel"/>.
/// </summary>
internal sealed class PanelHost(IPanelOwner owner) : IUiContextHost
{
    private readonly QuadMesh _quad = new();
    private readonly StandardMaterial3D _material = new() { ShadingMode = ShadingMode.Unshaded };
    private Texture2D? _texture;
    private bool _synced;

    public IPanelOwner Owner { get; } = owner;

    public RmlContext? Context { get; private set; }

    public UiServer? Server { get; private set; }

    public string Name => Owner.Name;

    public List<UiView> Views { get; } = [];

    /// <inheritdoc cref="UiPanel3D.Resolution"/>
    public Vector2I Resolution
    {
        get;
        set
        {
            value = new Vector2I(Math.Clamp(value.X, 1, 8192), Math.Clamp(value.Y, 1, 8192));
            if (field == value)
                return;
            field = value;
            Target.Width = value.X;
            Target.Height = value.Y;
            _texture?.SetGpuSourceSize(value.X, value.Y);
            _synced = false;
        }
    } = new(1024, 640);

    public float DpScale { get; set; } = 1f;

    public float PixelSize { get; set => Change(ref field, value); } = 0.001f;

    /// <summary>What an opaque panel is drawn over, sRGB.</summary>
    public Vector4 Background
    {
        get => Target.Background;
        set => Target.Background = value with { W = 1f };
    }

    public bool Transparent
    {
        get;
        set
        {
            Change(ref field, value);
            Target.Transparent = value;
        }
    }

    public bool Shaded { get; set => Change(ref field, value); }

    public float Brightness { get; set => Change(ref field, Math.Max(0f, value)); } = 1f;

    public bool IgnoreExposure { get; set; }

    public SubViewportUpdateMode UpdateMode { get; set; }

    public float MaxUpdateDistance { get; set; } = 30f;

    public PanelInputMode InputMode { get; set; } = PanelInputMode.Mouse;

    public float MaxInteractDistance { get; set; } = 4f;

    public bool RequireLineOfSight { get; set; } = true;

    public string ClickAction { get; set; } = "ui_accept";

    public bool HasFocus => Server?.PanelInFocus == this;

    public bool HasPointer { get; internal set; }

    /// <summary>The pointer's last panel pixel, while <see cref="HasPointer"/>.</summary>
    public Vector2 PointerPosition { get; internal set; }

    public UiPanelTarget Target { get; } = new() { Width = 1024, Height = 640, Background = new Vector4(20 / 255f, 23 / 255f, 28 / 255f, 1f) };

    /// <summary>A panel of an edited scene: renders once per document load, no input.</summary>
    public bool IsEditorPanel { get; private set; }

    /// <summary>Set by a document load (edit mode renders again).</summary>
    public bool ContentChanged { get; set; }

    /// <summary>The panel's texture (null before <see cref="Material"/>).</summary>
    public Texture2D? Texture => _texture;

    /// <summary>The quad's size in metres.</summary>
    public Vector2 QuadSize => new(Resolution.X * PixelSize, Resolution.Y * PixelSize);

    /// <summary>The emission energy an unshaded panel draws with now.</summary>
    public float EmissionEnergy => _material.EmissionEnergy;

    void IUiContextHost.OnLoaded(UiView view) => ContentChanged = true;

    /// <summary>Gives it a context.</summary>
    public void Open(UiServer server, bool editor)
    {
        IsEditorPanel = editor;
        Server = server;
        Context = server.AddPanel(this);
    }

    /// <summary>Gives the context back. The documents are gone by then.</summary>
    public void Close()
    {
        Server?.RemovePanel(this);
        (Context, Server, HasPointer) = (null, null, false);
    }

    /// <summary>The quad that shows it, as its settings are now.</summary>
    public QuadMesh Quad
    {
        get
        {
            Sync();
            return _quad;
        }
    }

    /// <summary>The material that shows it, on the quad or on another mesh, as its settings are now.</summary>
    public StandardMaterial3D Material
    {
        get
        {
            Sync();
            return _material;
        }
    }

    // ADR 0257: an unshaded IgnoreExposure panel's emission follows the view's exposure (re-uploaded only when it moves
    // more than 0.5 %, so an adapting camera does not rewrite the material every frame).
    public void ApplyExposure(RenderServer? render)
    {
        Sync();
        if (Shaded)
            return;
        var energy = Brightness;
        if (IgnoreExposure)
        {
            var exposure = render?.ExposureOf(Owner.Viewport) ?? 1f;
            if (exposure > 1e-6f)
                energy /= exposure;
        }

        var current = _material.EmissionEnergy;
        if (energy != current && (MathF.Abs(energy - current) > 0.005f * MathF.Max(MathF.Abs(current), 1e-6f) || energy == Brightness))
            _material.EmissionEnergy = energy;
    }

    private void Change<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        _synced = false;
    }

    private GpuImage? SampledImage() => Target.SampledImage;

    private void Sync()
    {
        if (_synced && _texture is not null)
            return;
        _synced = true;
        _texture ??= Texture2D.FromGpuSource(SampledImage, Resolution.X, Resolution.Y, Name); // a lambda over a local would allocate per call
        _quad.Size = QuadSize;
        _material.AlbedoTexture = _texture;
        _material.Transparency = Transparent ? AlphaMode.Blend : AlphaMode.Opaque;
        if (Shaded)
        {
            _material.ShadingMode = ShadingMode.BlinnPhong;
            _material.AlbedoColor = DrawingColor.White;
            _material.EmissionTexture = null;
            _material.EmissionColor = DrawingColor.Black;
            _material.EmissionEnergy = 0f;
        }
        else
        {
            // Unshaded: colour = emission = the panel × Brightness (the albedo only carries its alpha).
            _material.ShadingMode = ShadingMode.Unshaded;
            _material.AlbedoColor = DrawingColor.Black;
            _material.EmissionTexture = _texture;
            _material.EmissionColor = DrawingColor.White;
            _material.EmissionEnergy = Brightness;
        }
    }

    // ── Rays ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The panel pixel where a ray hits its front, and how far along that is in metres. Not <paramref name="bounded"/>: on its plane, past the edge too.</summary>
    public bool TryRayToPlane(Vector3 origin, Vector3 direction, bool bounded, out Vector2 pixel, out float distance)
    {
        pixel = default;
        distance = 0f;
        if (Owner.Mesh is { } mesh)
        {
            if (TryRayToMesh(mesh, origin, direction, out pixel, out distance))
                return true;
            // Held past the edge of a mesh (no plane to follow): the pointer stays where it was.
            if (bounded || !HasPointer)
                return false;
            pixel = PointerPosition;
            return true;
        }

        var inverse = Owner.Place.AffineInverse();
        var o = inverse * origin;
        var d = inverse.Basis * direction;
        if (!(d.Z < -1e-8f)) // parallel, or from behind
            return false;
        var t = -o.Z / d.Z;
        if (t < 0f)
            return false;
        var hit = o + d * t;
        var size = QuadSize;
        if (!(size.X > 0f && size.Y > 0f))
            return false;
        var u = hit.X / size.X + 0.5f;
        var v = 0.5f - hit.Y / size.Y;
        if (bounded && (u < 0f || u > 1f || v < 0f || v > 1f))
            return false;
        pixel = new Vector2(u * Resolution.X, v * Resolution.Y);
        distance = t * direction.Length();
        return true;
    }

    // Möller–Trumbore over the mesh's surfaces in local space: the nearest front-facing (counter-clockwise) triangle hit,
    // its UV interpolated. No allocation.
    private bool TryRayToMesh(Mesh mesh, Vector3 origin, Vector3 direction, out Vector2 pixel, out float distance)
    {
        pixel = default;
        distance = 0f;
        var inverse = Owner.Place.AffineInverse();
        var o = inverse * origin;
        var d = inverse.Basis * direction;
        var best = float.MaxValue;
        var bestUv = Vector2.Zero;
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            var positions = surface.Positions;
            var uvs = surface.UVs;
            var indices = surface.Indices;
            if (uvs.Length != positions.Length)
                continue; // no UVs: nothing maps the panel
            var count = indices.Length > 0 ? indices.Length : positions.Length;
            for (var t = 0; t + 2 < count; t += 3)
            {
                int i0 = t, i1 = t + 1, i2 = t + 2;
                if (indices.Length > 0)
                    (i0, i1, i2) = (indices[t], indices[t + 1], indices[t + 2]);
                if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length || (uint)i2 >= (uint)positions.Length)
                    continue;
                var p0 = positions[i0];
                var e1 = positions[i1] - p0;
                var e2 = positions[i2] - p0;
                if (Vector3.Dot(Vector3.Cross(e1, e2), d) >= 0f)
                    continue; // parallel, or the back face
                var h = Vector3.Cross(d, e2);
                var a = Vector3.Dot(e1, h);
                var f = 1f / a;
                var sv = o - p0;
                var u = f * Vector3.Dot(sv, h);
                if (u < 0f || u > 1f)
                    continue;
                var q = Vector3.Cross(sv, e1);
                var v = f * Vector3.Dot(d, q);
                if (v < 0f || u + v > 1f)
                    continue;
                var along = f * Vector3.Dot(e2, q);
                if (along < 0f || along >= best)
                    continue;
                best = along;
                bestUv = uvs[i0] * (1f - u - v) + uvs[i1] * u + uvs[i2] * v;
            }
        }

        if (best == float.MaxValue)
            return false;
        pixel = new Vector2(bestUv.X * Resolution.X, bestUv.Y * Resolution.Y);
        distance = best * direction.Length();
        return true;
    }

    /// <summary>The panel's bounds in world space (the quad, or the mesh's).</summary>
    public Aabb WorldBounds()
    {
        var size = QuadSize;
        var local = Owner.Mesh is { } mesh ? mesh.Bounds : new Aabb(new Vector3(-size.X / 2, -size.Y / 2, 0), new Vector3(size.X / 2, size.Y / 2, 0));
        return local.Transform(Owner.Place.ToMatrix4x4());
    }
}
