using DrawingColor = System.Drawing.Color;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Text in the 3D world (Godot's <c>Label3D</c>, ADRs 0200 and 0251): glyph quads from <see cref="Font"/>'s atlas at
/// <see cref="FontSize"/>, one world unit per <see cref="PixelSize"/>⁻¹ pixels, aligned around the node. Lines break at
/// <c>\n</c> and, with <see cref="Autowrap"/>, inside <see cref="Width"/>; characters the font lacks come from its
/// fallbacks, then from the project's <see cref="Localization.FontFallbackTable"/> for the current locale (CJK text).
/// <see cref="FixedSize"/> keeps one label pixel one screen pixel at any distance. The outline
/// (<see cref="OutlineSize"/>, <see cref="OutlineModulate"/>) draws first, at <see cref="OutlineRenderPriority"/>.
/// Unshaded, blended and double-sided by default, like Godot; <see cref="Billboard"/> turns it toward the camera and
/// <see cref="NoDepthTest"/> keeps it visible through geometry (name tags). Without a <see cref="Font"/> it uses the
/// engine's Lato Latin, like Godot's default font. <see cref="Text"/> is shown translated (<see cref="Node.Atr"/>). The mesh
/// is rebuilt only when a property or the locale changes. For menus and HUDs use the UI (<see cref="UiDocument"/>).
/// </summary>
[EditorIcon("letter-t")]
public class Label3D : GeometryInstance3D
{
    /// <summary>The font used when <see cref="Font"/> is null.</summary>
    public const string DefaultFontPath = "Assets/UI/fonts/LatoLatin-Regular.ttf";

    private readonly ArrayMesh _mesh = new();
    private readonly List<(bool Outline, Texture2D Page, StandardMaterial3D Material)> _materials = [];
    private int _builtStamp = -1;
    private int _meshStamp = -1;
    private int _meshVersion = -1;
    private string _shown = "";

    [Export(Translatable = true)]
    public string Text
    {
        get;
        set => Changed(ref field, value ?? "");
    } = "";

    /// <summary>The font; null uses <see cref="DefaultFontPath"/>.</summary>
    [Export]
    public Font? Font
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            RenderStamp++;
        }
    }

    /// <summary>Glyph size in pixels (Godot's default 32).</summary>
    [Export(Range = "1,256,1")]
    public int FontSize
    {
        get;
        set => Changed(ref field, Math.Max(1, value));
    } = 32;

    /// <summary>World units per pixel (Godot's default 0.005).</summary>
    [Export(Range = "0.0001,1,0.0001")]
    public float PixelSize
    {
        get;
        set => Changed(ref field, value);
    } = 0.005f;

    /// <summary>The text's colour (sRGB, alpha blends).</summary>
    [Export]
    public DrawingColor Modulate
    {
        get;
        set => Changed(ref field, value);
    } = DrawingColor.White;

    /// <summary>Outline thickness in pixels (Godot's default 12; 0 = none).</summary>
    [Export(Range = "0,127,1")]
    public int OutlineSize
    {
        get;
        set => Changed(ref field, Math.Max(0, value));
    } = 12;

    /// <summary>The outline's colour (sRGB, alpha blends); fully transparent draws none.</summary>
    [Export]
    public DrawingColor OutlineModulate
    {
        get;
        set => Changed(ref field, value);
    } = DrawingColor.Black;

    /// <summary>Where the line sits across the node: its left edge, centre or right edge on it (Fill = Left).</summary>
    [Export]
    public HorizontalAlignment HorizontalAlignment
    {
        get;
        set => Changed(ref field, value);
    } = HorizontalAlignment.Center;

    /// <summary>Where the line (the font's height) sits against the node.</summary>
    [Export]
    public VerticalAlignment VerticalAlignment
    {
        get;
        set => Changed(ref field, value);
    } = VerticalAlignment.Center;

    /// <summary>The width in pixels that <see cref="Autowrap"/> wraps in and the lines align across (Godot's default 500).</summary>
    [Export(Range = "0,4096,1")]
    public float Width
    {
        get;
        set => Changed(ref field, MathF.Max(0f, value));
    } = 500f;

    /// <summary>How lines wider than <see cref="Width"/> break (Godot's <c>autowrap_mode</c>; off by default).</summary>
    [Export]
    public AutowrapMode Autowrap
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>Extra pixels between lines (Godot's <c>line_spacing</c>).</summary>
    [Export(Range = "-64,256,1")]
    public float LineSpacing
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>Shows the text in upper case (Godot's <c>uppercase</c>; the current culture's rules).</summary>
    [Export]
    public bool Uppercase
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>
    /// Keeps the label's size on screen constant (Godot's <c>fixed_size</c>): one label pixel is one framebuffer pixel
    /// at any distance, for name tags and debug text. Scaled on the CPU like the billboard, per view.
    /// </summary>
    [Export]
    public bool FixedSize
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>
    /// <see cref="SpriteAlphaCut.Discard"/> draws the glyphs as an alpha-tested cutout (depth-writing, sorted with opaque
    /// geometry, hard edges); the default blends them.
    /// </summary>
    [Export]
    public SpriteAlphaCut AlphaCut
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>The text's draw order among transparent surfaces (Godot's <c>render_priority</c>, default 0).</summary>
    [Export(Range = "-128,127,1")]
    public int TextRenderPriority
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>Shifts the text in pixels (+Y up).</summary>
    [Export]
    public Vector2 Offset
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>Faces the camera (Godot's <c>billboard</c>; see <see cref="Sprite3D.Billboard"/>).</summary>
    [Export]
    public BillboardMode Billboard { get; set; }

    /// <summary>Draws over geometry in front of it (Godot's <c>no_depth_test</c>; <see cref="StandardMaterial3D.NoDepthTest"/>).</summary>
    [Export]
    public bool NoDepthTest
    {
        get;
        set => Changed(ref field, value);
    }

    /// <summary>Lit by the scene's lights instead of unshaded.</summary>
    [Export]
    public bool Shaded
    {
        get;
        set => Changed(ref field, value);
    }

    [Export]
    public bool DoubleSided
    {
        get;
        set => Changed(ref field, value);
    } = true;

    /// <summary>
    /// The outline's draw order among transparent surfaces (Godot's default −1). The text draws at 0, so it lands on its
    /// outline. (<see cref="VisualInstance3D.RenderPriority"/> is node order, not Godot's material <c>render_priority</c>.)
    /// </summary>
    [Export(Range = "-128,127,1")]
    public int OutlineRenderPriority
    {
        get;
        set => Changed(ref field, value);
    } = -1;

    /// <summary>
    /// Divides the text's colour by the view's exposure (manual × the world's × auto exposure; ADR 0257), so a sign keeps
    /// its authored brightness while the camera adapts. The tonemap (ACES) still applies. Off by default (Godot tonemaps
    /// labels); only unshaded labels drawn by the batched renderer use it (<see cref="IsBatchedText"/>).
    /// </summary>
    [Export]
    public bool IgnoreExposure { get; set; }

    internal override BillboardMode RenderBillboard => Billboard;

    internal override float RenderFixedPixelSize => FixedSize ? PixelSize : 0f;

    /// <summary>
    /// Drawn by the batched <see cref="Text3DRenderer"/> (ADR 0258): every unshaded label, except a cutout that casts
    /// shadows. Lit labels and shadow-casting cutouts stay a mesh on the mesh batcher (ADR 0251).
    /// </summary>
    internal bool IsBatchedText => !Shaded && !(AlphaCut == SpriteAlphaCut.Discard && CastShadows);

    /// <summary>The label's local bounds as built (empty without text), for editor focus and culling.</summary>
    public Aabb GetAabb()
    {
        SyncGlyphs();
        return Run.Bounds;
    }

    /// <summary>The lines as last laid out (translated, wrapped).</summary>
    public IReadOnlyList<string> GetLines()
    {
        SyncGlyphs();
        return Run.Lines;
    }

    internal override Mesh? GetRenderMesh()
    {
        if (Text.Length == 0 || IsBatchedText)
            return null;
        SyncGlyphs();
        if (_meshVersion != Run.Version || _meshStamp != RenderStamp)
        {
            (_meshVersion, _meshStamp) = (Run.Version, RenderStamp);
            BuildMesh();
        }

        return _mesh.SurfaceCount > 0 ? _mesh : null;
    }

    /// <summary>The label's glyphs, as of <see cref="SyncGlyphs"/> (label space, world units).</summary>
    internal LabelRun Run { get; } = new();

    /// <summary>How the batched renderer draws <see cref="Run"/>.</summary>
    internal LabelLook Look => new()
    {
        Color = Linear(Modulate),
        OutlineColor = Linear(OutlineModulate),
        Billboard = Billboard,
        FixedPixelSize = RenderFixedPixelSize,
        Priority = TextRenderPriority,
        OutlinePriority = OutlineRenderPriority,
        ObjectId = ObjectId,
        NoDepthTest = NoDepthTest,
        Cutout = AlphaCut == SpriteAlphaCut.Discard,
        DoubleSided = DoubleSided,
        IgnoreExposure = IgnoreExposure,
    };

    /// <summary>Lays the glyphs out again when the text, a property or the locale changed.</summary>
    internal void SyncGlyphs()
    {
        if (_builtStamp != RenderStamp)
        {
            _builtStamp = RenderStamp;
            _shown = IsInsideTree ? Atr(Text) : Text;
        }

        Run.Update(_shown, new LabelLayout
        {
            Font = Font,
            FontSize = FontSize,
            PixelSize = PixelSize,
            OutlineSize = OutlineModulate.A > 0 ? OutlineSize : 0,
            HorizontalAlignment = HorizontalAlignment,
            VerticalAlignment = VerticalAlignment,
            Width = Width,
            Autowrap = Autowrap,
            LineSpacing = LineSpacing,
            Uppercase = Uppercase,
            Offset = Offset,
        });
    }

    protected override void OnLocaleChanged() => RenderStamp++;

    protected override void OnExitTree()
    {
        RenderServer?.Text3D?.Release(Run);
        base.OnExitTree();
    }

    protected override void ReleaseRenderResources()
    {
        RenderServer?.Text3D?.Release(Run);
        base.ReleaseRenderResources();
    }

    // One surface per atlas page, the outline's first.
    private void BuildMesh()
    {
        _mesh.ClearSurfaces();
        var glyphs = Run.Glyphs;
        for (var first = 0; first < glyphs.Length; first++)
        {
            var (page, outline) = (glyphs[first].Page, glyphs[first].Outline);
            if (IndexOf(glyphs, page, outline) != first)
                continue; // done with an earlier glyph on the same page
            var count = 0;
            foreach (ref readonly var glyph in glyphs)
            {
                if (glyph.Outline == outline && ReferenceEquals(glyph.Page, page))
                    count++;
            }

            var positions = new Vector3[count * 4];
            var normals = new Vector3[count * 4];
            var uvs = new Vector2[count * 4];
            var indices = new int[count * 6];
            var q = 0;
            foreach (ref readonly var glyph in glyphs)
            {
                if (glyph.Outline != outline || !ReferenceEquals(glyph.Page, page))
                    continue;
                var (r, uv) = (glyph.Rect, glyph.Uv);
                var v = q * 4;
                // Bottom-left, bottom-right, top-right, top-left facing +Z (QuadMesh's order).
                positions[v] = new Vector3(r.X, r.Y, 0);
                positions[v + 1] = new Vector3(r.Z, r.Y, 0);
                positions[v + 2] = new Vector3(r.Z, r.W, 0);
                positions[v + 3] = new Vector3(r.X, r.W, 0);
                uvs[v] = new Vector2(uv.X, uv.W);
                uvs[v + 1] = new Vector2(uv.Z, uv.W);
                uvs[v + 2] = new Vector2(uv.Z, uv.Y);
                uvs[v + 3] = new Vector2(uv.X, uv.Y);
                for (var n = 0; n < 4; n++)
                    normals[v + n] = Vector3.UnitZ;
                var t = q * 6;
                (indices[t], indices[t + 1], indices[t + 2]) = (v, v + 1, v + 2);
                (indices[t + 3], indices[t + 4], indices[t + 5]) = (v, v + 2, v + 3);
                q++;
            }

            _mesh.AddSurface(positions, normals, uvs, indices, MaterialFor(outline, page));
        }
    }

    private static int IndexOf(ReadOnlySpan<TextGlyph> glyphs, Texture2D page, bool outline)
    {
        var i = 0;
        while (glyphs[i].Outline != outline || !ReferenceEquals(glyphs[i].Page, page))
            i++;
        return i;
    }

    private static Vector4 Linear(DrawingColor c) =>
        new(ColorSpace.SrgbToLinear(c.R / 255f), ColorSpace.SrgbToLinear(c.G / 255f), ColorSpace.SrgbToLinear(c.B / 255f), c.A / 255f);

    private StandardMaterial3D MaterialFor(bool outline, Texture2D page)
    {
        StandardMaterial3D? material = null;
        foreach (var entry in _materials)
            if (entry.Outline == outline && ReferenceEquals(entry.Page, page))
                material = entry.Material;
        if (material is null)
        {
            material = new StandardMaterial3D { AlbedoTexture = page, Transparency = AlphaMode.Blend };
            _materials.Add((outline, page, material));
        }

        material.AlbedoColor = outline ? OutlineModulate : Modulate;
        material.ShadingMode = Shaded ? ShadingMode.BlinnPhong : ShadingMode.Unshaded;
        material.DoubleSided = DoubleSided;
        material.NoDepthTest = NoDepthTest;
        material.Transparency = AlphaCut == SpriteAlphaCut.Discard ? AlphaMode.Cutout : AlphaMode.Blend;
        material.RenderPriority = outline ? OutlineRenderPriority : TextRenderPriority;
        return material;
    }

    private void Changed<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        RenderStamp++;
    }
}
