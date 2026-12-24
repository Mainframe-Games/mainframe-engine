using DrawingColor = System.Drawing.Color;
using System.Drawing;
using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;


/// <summary>
/// Base of visuals drawn from a <see cref="Mesh"/> and <see cref="Material"/>s (Godot's <c>GeometryInstance3D</c>).
/// They do not draw themselves: the render server batches every instance in the world by pipeline, material and
/// mesh into instanced draws (opaque front-to-back by state, transparent back to front), culls them against the
/// camera frustum, draws them into the shadow maps and the object-ID pass.
/// </summary>
[EditorIcon("cube-unfolded")]
public abstract class GeometryInstance3D : VisualInstance3D
{
    /// <summary>Replaces the material of every surface (null: each surface's own material).</summary>
    [Export]
    public Material? MaterialOverride
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// Drawn over every surface after its own material (Godot's <c>material_overlay</c>), with its
    /// <see cref="Material.NextPass"/> chain: highlights, outlines. Overlay draws test depth less-or-equal, so they land
    /// exactly on the surface; they cast no shadows and are not picked.
    /// </summary>
    [Export]
    public Material? MaterialOverlay
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// Level-of-detail bias (G6.4, Godot's <c>lod_bias</c>): above 1 keeps finer levels of the mesh's surfaces
    /// (<see cref="MeshSurface.Lods"/>) further away, below 1 drops to coarser ones sooner. Default 1.
    /// </summary>
    [ExportGroup("LOD")]
    [Export(Range = "0.01,128,0.01")]
    public float LodBias
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    } = 1f;

    /// <summary>The coarsest level of detail any surface drew in the last prepared view (G6.4; 0 = the surfaces).</summary>
    internal int RenderLod;

    /// <summary>
    /// Distance from the camera (to the centre of the world bounds) below which the instance is not drawn, in the main
    /// pass or the shadow maps (Godot's <c>visibility_range_begin</c>, an HLOD distance); 0 = no lower bound.
    /// </summary>
    [ExportGroup("Visibility range")]
    [Export(Range = "0,100000,0.01")]
    public float VisibilityRangeBegin
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>Distance from which the instance is no longer drawn (Godot's <c>visibility_range_end</c>); 0 = no upper bound.</summary>
    [Export(Range = "0,100000,0.01")]
    public float VisibilityRangeEnd
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// Half the width of the fade band around <see cref="VisibilityRangeBegin"/> (Godot's <c>visibility_range_begin_margin</c>):
    /// with <see cref="VisibilityRangeFadeMode.Self"/> the instance dithers in from <c>begin − margin</c> and is whole
    /// from <c>begin + margin</c>. Ignored with <see cref="VisibilityRangeFadeMode.Disabled"/>.
    /// </summary>
    [Export(Range = "0,100000,0.01")]
    public float VisibilityRangeBeginMargin
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// Half the width of the fade band around <see cref="VisibilityRangeEnd"/> (Godot's <c>visibility_range_end_margin</c>):
    /// with <see cref="VisibilityRangeFadeMode.Self"/> the instance is whole until <c>end − margin</c> and gone from
    /// <c>end + margin</c>. A stand-in whose <see cref="VisibilityRangeBegin"/> and margin match fills exactly the pixels
    /// this one leaves (give both the same <see cref="CustomAabb"/> so they measure the same distance).
    /// </summary>
    [Export(Range = "0,100000,0.01")]
    public float VisibilityRangeEndMargin
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// How the instance crosses its visibility range's ends (Godot's <c>visibility_range_fade_mode</c>; default
    /// <see cref="VisibilityRangeFadeMode.Disabled"/>, a switch in one frame).
    /// </summary>
    [Export]
    public VisibilityRangeFadeMode VisibilityRangeFadeMode
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// True when <paramref name="distance"/> lies in [<paramref name="begin"/>, <paramref name="end"/>), a bound of 0
    /// (or less) being open.
    /// </summary>
    public static bool IsInVisibilityRange(float distance, float begin, float end) =>
        (begin <= 0f || distance >= begin) && (end <= 0f || distance < end);

    /// <summary>
    /// The fade of an instance at <paramref name="distance"/> with fade bands of ±<paramref name="beginMargin"/> around
    /// <paramref name="begin"/> and ±<paramref name="endMargin"/> around <paramref name="end"/> (a bound or margin of 0
    /// has no band): a fragment whose dither threshold <c>t</c> (0..1) satisfies <c>t &lt; X &amp;&amp; t ≥ Y</c> is
    /// drawn, so (1, 0) draws it whole. The incoming and outgoing instances at one distance keep complementary pixels
    /// (<c>include/visibility_fade.slang</c>, as the foliage cross-fade, ADR 0172).
    /// </summary>
    public static Vector2 VisibilityFade(float distance, float begin, float end, float beginMargin, float endMargin)
    {
        var fadeIn = begin > 0f && beginMargin > 0f ? Math.Clamp((distance - (begin - beginMargin)) / (2f * beginMargin), 0f, 1f) : 1f;
        var fadeOut = end > 0f && endMargin > 0f ? Math.Clamp((distance - (end - endMargin)) / (2f * endMargin), 0f, 1f) : 0f;
        return new Vector2(fadeIn, fadeOut);
    }

    // The distances the instance draws between: the begin and end pushed out by their margins while it fades (0 = open).
    private (float Begin, float End) DrawnRange => VisibilityRangeFadeMode == VisibilityRangeFadeMode.Self
        ? (MathF.Max(VisibilityRangeBegin - MathF.Max(VisibilityRangeBeginMargin, 0f), 0f),
            VisibilityRangeEnd > 0f ? VisibilityRangeEnd + MathF.Max(VisibilityRangeEndMargin, 0f) : 0f)
        : (VisibilityRangeBegin, VisibilityRangeEnd);

    /// <summary>
    /// Whether the instance is drawn for a camera at <paramref name="cameraPosition"/>, given its world bounds: the
    /// distance to their centre is in [<see cref="VisibilityRangeBegin"/>, <see cref="VisibilityRangeEnd"/>), widened by
    /// the margins with <see cref="VisibilityRangeFadeMode.Self"/>. Instanced tree levels that choose their trees per
    /// instance override it (ADR 0172).
    /// </summary>
    public virtual bool IsInVisibilityRange(Vector3 cameraPosition, in Aabb worldBounds)
    {
        if (VisibilityRangeBegin <= 0f && VisibilityRangeEnd <= 0f)
            return true;
        var (begin, end) = DrawnRange;
        return IsInVisibilityRange(Vector3.Distance(cameraPosition, worldBounds.Center), begin, end);
    }

    /// <summary>
    /// The instance's fade for a camera at <paramref name="cameraPosition"/> (<see cref="VisibilityFade"/>): (1, 0), whole,
    /// unless <see cref="VisibilityRangeFadeMode.Self"/> and the distance is inside a band.
    /// </summary>
    internal Vector2 GetVisibilityFade(Vector3 cameraPosition, in Aabb worldBounds)
    {
        if (VisibilityRangeFadeMode != VisibilityRangeFadeMode.Self || (VisibilityRangeBeginMargin <= 0f && VisibilityRangeEndMargin <= 0f)
            || (VisibilityRangeBegin <= 0f && VisibilityRangeEnd <= 0f))
            return new Vector2(1f, 0f);
        return VisibilityFade(Vector3.Distance(cameraPosition, worldBounds.Center), VisibilityRangeBegin, VisibilityRangeEnd,
            VisibilityRangeBeginMargin, VisibilityRangeEndMargin);
    }

    /// <summary>
    /// True when the node casts into the fine shadow passes over a range of its own rather than where it is drawn
    /// (ADR 0179: a <see cref="Ecs.Forest"/>'s coarse shadow level casts from where its finer casting levels end).
    /// </summary>
    internal virtual bool HasShadowRange => false;

    /// <summary>How the renderer turns the node toward each view's camera (ADR 0199); <see cref="Sprite3D.Billboard"/>.</summary>
    internal virtual BillboardMode RenderBillboard => BillboardMode.Disabled;

    /// <summary>
    /// World units per mesh pixel of a node drawn at a constant screen size (<see cref="LabelStyle.FixedSize"/>), or 0: the
    /// mesh renderer scales its model matrix per view so that one mesh pixel covers one framebuffer pixel.
    /// </summary>
    internal virtual float RenderFixedPixelSize => 0f;

    /// <summary>
    /// Whether the node casts into the fine shadow passes for a camera at <paramref name="cameraPosition"/>: its
    /// <see cref="IsInVisibilityRange(Vector3, in Aabb)"/> unless it <see cref="HasShadowRange"/>.
    /// </summary>
    internal virtual bool IsInShadowRange(Vector3 cameraPosition, in Aabb worldBounds) => IsInVisibilityRange(cameraPosition, worldBounds);

    /// <summary>
    /// Which shadow passes the instance casts into (ADR 0167; default <see cref="MainframeEngine.ShadowCasterLod.All"/>):
    /// <see cref="MainframeEngine.ShadowCasterLod.Fine"/> skips the primary light's coarse passes (its last
    /// <see cref="DirectionalLight.CoarseCascades"/> cascades and its far shadow), <see cref="MainframeEngine.ShadowCasterLod.Coarse"/>
    /// casts into them from any distance (and into the fine ones while in range, or its shadow range: ADR 0179). Levels of
    /// detail use it so far cascades and the far shadow draw cheap casters.
    /// </summary>
    [Export]
    public ShadowCasterLod ShadowCasterLod
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>
    /// How the instance takes part in baked global illumination (Godot's <c>gi_mode</c>; ADR 0170): <see cref="GIMode.Static"/>
    /// (default) instances occlude and bounce light in a <see cref="Ecs.LightProbeBake"/> bake; every lit surface, static or
    /// not, samples the probes.
    /// </summary>
    [Export]
    public GIMode GIMode { get; set; } = GIMode.Static;

    /// <summary>
    /// Replaces the node's local bounds (the mesh's, or a multimesh's over all its instances) for frustum culling, shadow
    /// caster culling and the visibility range (Godot's <c>custom_aabb</c>); null: the computed bounds. Levels of detail
    /// share one so they switch at the same distance (ADR 0158). Not saved.
    /// </summary>
    public Aabb? CustomAabb
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    internal override bool IsBatched => true;

    /// <summary>The mesh to draw this frame (null or empty: nothing).</summary>
    internal abstract Mesh? GetRenderMesh();

    /// <summary>The skin palette and posed bounds of a skinned instance this frame (ADR 0207); null for static geometry.</summary>
    internal virtual SkinState? PrepareSkin(ulong frame) => null;

    /// <summary>The material of surface <paramref name="surface"/>: the override, else the mesh's, else the default.</summary>
    internal virtual Material GetRenderMaterial(Mesh mesh, int surface) =>
        MaterialOverride ?? mesh.GetSurfaceMaterial(surface) ?? StandardMaterial3D.Default;

    /// <summary>Object id written by the ID pass: the node's <see cref="Node.Id"/> (0 is "nothing").</summary>
    public uint ObjectId => (uint)(ulong)Id;

    // ── Render-server state (render thread) ────────────────────────────────────
    // What the node's GPU references were resolved from; any change re-resolves them (MeshRenderer.Sync).
    internal Mesh? ResolvedMesh;
    internal int ResolvedMeshGeneration = -1;
    internal Material? ResolvedOverride;
    internal int ResolvedStamp;
    internal MeshGpu? GpuMesh;

    /// <summary>The mesh and materials the node shares with others that draw alike (<see cref="RenderInstance.Set"/>).</summary>
    internal RenderSet? GpuSet;
    internal MaterialGpu?[] GpuMaterials = [];
    internal Material? ResolvedOverlay;
    internal int ResolvedChainGeneration;

    /// <summary>Extra passes: each surface material's next-pass chain, then the overlay chain over every surface.</summary>
    internal MeshExtraPass[] GpuExtraPasses = [];

    /// <summary>Bumped by subclasses when their generated mesh or materials change.</summary>
    internal int RenderStamp
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>The node's entity in its world's <see cref="RenderWorld"/> (<c>default</c> outside a tree).</summary>
    internal Entity RenderEntity;

    /// <summary>The node's place, from 1, among those waiting to be read again (<see cref="RenderWorld.MarkDirty"/>); 0: up to date.</summary>
    internal int RenderDirtyPlace;

    /// <summary>
    /// True when everything the renderer reads from the node calls <see cref="MarkRenderDirty"/> as it changes, so an
    /// unchanged node is not asked again; false: the renderer asks it for every view.
    /// </summary>
    internal virtual bool ReportsRenderChanges => false;

    /// <summary>Whether the class may override <see cref="IsInVisibilityRange(Vector3, in Aabb)"/>: then it is called for every view.</summary>
    internal virtual bool MayOverrideRange => true;

    /// <summary>The distances the instance draws between, for the render world (<see cref="DrawnRange"/>).</summary>
    internal RenderRange GetRenderRange(float maxScale)
    {
        var (begin, end) = DrawnRange;
        var fadesIn = VisibilityRangeBegin > 0f && VisibilityRangeBeginMargin > 0f;
        var fadesOut = VisibilityRangeEnd > 0f && VisibilityRangeEndMargin > 0f;
        return new RenderRange
        {
            Begin = begin,
            End = end,
            LodBias = LodBias,
            MaxScale = maxScale,
            WholeBegin = fadesIn ? VisibilityRangeBegin + VisibilityRangeBeginMargin : 0f,
            WholeEnd = fadesOut ? VisibilityRangeEnd - VisibilityRangeEndMargin : float.PositiveInfinity,
        };
    }

    /// <summary>Has the renderer read the node again: call it when anything it reads has changed.</summary>
    private protected sealed override void MarkRenderDirty()
    {
        if (VisualWorld is { } world && RenderEntity != default)
            world.RenderWorld.MarkDirty(this);
    }

    /// <summary>The node's GPU objects are being released: nothing may draw from its columns before they are read again.</summary>
    internal void DropRenderColumns()
    {
        if (VisualWorld is not { } world || RenderEntity == default)
            return;
        world.RenderWorld.Instance(this).Flags = RenderInstanceFlags.None;
        world.RenderWorld.MarkDirty(this);
    }

    private protected override void OnGlobalTransformInvalidated() => MarkRenderDirty();

    private protected override void OnVisibilityInTreeChanged()
    {
        base.OnVisibilityInTreeChanged();
        MarkRenderDirty();
    }

    protected override void OnEnterTree()
    {
        TrackGlobalTransformChanges(true);
        base.OnEnterTree();
    }

    protected override void OnExitTree()
    {
        TrackGlobalTransformChanges(false);
        base.OnExitTree();
    }

    /// <summary>Last frame's model matrix for motion vectors (ADR 0163), for nodes the render world does not hold the matrix of; tracked while the depth prepass draws the node.</summary>
    internal MotionHistory Motion;

    /// <summary>A skinned instance's own pre-skinned vertex buffers (ADR 0207), else null.</summary>
    internal SkinnedMeshGpu? GpuSkin;

    protected override void ReleaseRenderResources()
    {
        RenderServer?.ReleaseGeometry(this); // also the instance buffer of a MultiMeshInstance3D
        base.ReleaseRenderResources();
    }
}

/// <summary>
/// How a <see cref="GeometryInstance3D"/> crosses the ends of its visibility range (Godot's <c>VisibilityRangeFadeMode</c>).
/// </summary>
public enum VisibilityRangeFadeMode : byte
{
    /// <summary>Appears and disappears in one frame; the margins are ignored.</summary>
    Disabled,

    /// <summary>
    /// Dithers in and out over ±the margins around each end, in the scene, the depth prepass and the shadow maps (TAA
    /// turns the dither into a fade). <see cref="StandardMaterial3D"/> surfaces of single instances only: multimeshes,
    /// foliage (its own <see cref="FoliageMaterial3D.InstanceVisibility"/>), terrain, water, impostors and spatial shaders
    /// switch at the outer edges of the bands.
    /// </summary>
    Self,
}

/// <summary>How a <see cref="GeometryInstance3D"/> takes part in baked lighting (Godot's <c>GIMode</c>).</summary>
public enum GIMode : byte
{
    /// <summary>Not in the bake (it still receives the probes' light).</summary>
    Disabled,

    /// <summary>Occludes and bounces light in the bake.</summary>
    Static,

    /// <summary>Moves: not in the bake; receives the probes' light.</summary>
    Dynamic,
}

/// <summary>
/// Draws a <see cref="MainframeEngine.Mesh"/> (Godot's <c>MeshInstance3D</c>): primitives, imported models, procedural
/// geometry. A mesh with skinning weights (<see cref="MeshSurface.Joints"/>) deforms with the <see cref="Skeleton3D"/>
/// named by <see cref="Skeleton"/> (ADR 0207): the renderer pre-skins it on the GPU each frame, so shadows, overlays, the
/// depth prepass and picking all see the pose.
/// </summary>
[EditorIcon("cube")]
public class MeshInstance3D : GeometryInstance3D
{
    [Export]
    public Mesh? Mesh
    {
        get;
        set
        {
            field = value;
            MarkRenderDirty();
        }
    }

    /// <summary>The skeleton a skinned mesh follows (Godot's <c>skeleton</c>; default the parent). Ignored for static meshes.</summary>
    [Export(NodeType = typeof(Skeleton3D))]
    public NodePath Skeleton { get; set; } = "..";

    /// <summary>Maps the mesh's joints to the skeleton's bones (null: joint <c>i</c> is bone <c>i</c>, bound at its rest).</summary>
    [Export]
    public Skin? Skin { get; set; }

    internal override Mesh? GetRenderMesh() => Mesh;

    // Every property the renderer reads marks the node; a skinned mesh follows its skeleton and is asked each frame.
    internal override bool ReportsRenderChanges => true;

    internal override bool MayOverrideRange => GetType() != typeof(MeshInstance3D);

    // Render-server state: the palette and posed bounds (built once per frame while the instance is drawn).
    internal SkinState? SkinPose;

    /// <summary>The skeleton a skinned mesh deforms with this frame (null: not skinned, or no skeleton found).</summary>
    public Skeleton3D? GetSkeleton() =>
        Mesh is { IsSkinned: true } && !Skeleton.IsEmpty ? GetNodeOrNull<Skeleton3D>(Skeleton) : null;

    /// <summary>
    /// Builds the skin palette and posed bounds for the current pose (once per <paramref name="frame"/>); null when the
    /// instance is not skinned this frame.
    /// </summary>
    internal override SkinState? PrepareSkin(ulong frame)
    {
        if (Mesh is not { } mesh || GetSkeleton() is not { } skeleton)
            return null;
        var state = SkinPose ??= new SkinState();
        if (state.PreparedFrame == frame)
            return state.JointCount > 0 ? state : null;
        state.PreparedFrame = frame;
        Matrix4x4.Invert(ModelMatrix, out var meshInverse);
        var skeletonToMesh = skeleton.ModelMatrix * meshInverse;
        return state.Update(mesh, Skin, skeleton.Pose, skeletonToMesh) ? state : null;
    }
}

/// <summary>How a <see cref="Sprite3D"/> treats its texture's alpha.</summary>
public enum SpriteAlphaCut : byte
{
    /// <summary>Alpha blended, sorted back to front.</summary>
    Disabled,

    /// <summary>Alpha tested at 0.5: opaque pass, casts cutout-free shadows.</summary>
    Discard,
}

/// <summary>
/// A textured quad in the XY plane facing +Z, sized from the texture (Godot's <c>Sprite3D</c>): one world unit per
/// <see cref="PixelSize"/>⁻¹ pixels. Unshaded and double-sided by default, like Godot. Drawn through the mesh
/// batcher, but each sprite owns its quad mesh and material (one draw per sprite; share a
/// <see cref="MeshInstance3D"/> with a <see cref="QuadMesh"/> and material to batch many). <see cref="Billboard"/>
/// turns it toward each view's camera, shadows included; <see cref="FlipH"/>/<see cref="FlipV"/> mirror the texture.
/// </summary>
[EditorIcon("photo")]
public class Sprite3D : GeometryInstance3D
{
    private readonly QuadMesh _quad = new();
    private readonly StandardMaterial3D _material = new() { DoubleSided = true, ShadingMode = ShadingMode.Unshaded, Transparency = AlphaMode.Blend };
    private int _builtTextureVersion = -1;
    private Texture2D? _builtTexture;

    [Export]
    public Texture2D? Texture
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    /// <summary>World units per texture pixel.</summary>
    [Export(Range = "0.0001,1,0.0001")]
    public float PixelSize
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    } = 0.01f;

    /// <summary>Tint (sRGB) multiplied with the texture.</summary>
    [Export]
    public DrawingColor Modulate
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    } = DrawingColor.White;

    /// <summary>Lit by the scene's lights instead of unshaded.</summary>
    [Export]
    public bool Shaded
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    [Export]
    public bool DoubleSided
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    } = true;

    [Export]
    public SpriteAlphaCut AlphaCut
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    /// <summary>Shifts the quad (pixels × <see cref="PixelSize"/>); the default centres it.</summary>
    [Export]
    public Vector2 Offset
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    /// <summary>
    /// Faces the camera (Godot's <c>billboard</c>): <see cref="BillboardMode.FixedY"/> keeps the sprite upright. The node's
    /// position and scale are kept and its rotation is ignored; shadows cast from the quad as the main camera sees it.
    /// </summary>
    [Export]
    public BillboardMode Billboard { get; set; }

    /// <summary>Mirrors the texture horizontally (a UV flip: the quad, its <see cref="Offset"/> and its normal stay).</summary>
    [Export]
    public bool FlipH
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    /// <summary>Mirrors the texture vertically (a UV flip).</summary>
    [Export]
    public bool FlipV
    {
        get;
        set
        {
            field = value;
            RenderStamp++;
        }
    }

    internal override BillboardMode RenderBillboard => Billboard;

    internal override Mesh? GetRenderMesh()
    {
        if (Texture is not { } texture)
            return null;
        Sync(texture);
        return _quad;
    }

    internal override Material GetRenderMaterial(Mesh mesh, int surface) => MaterialOverride ?? _material;

    private void Sync(Texture2D texture)
    {
        if (ReferenceEquals(texture, _builtTexture) && texture.Version == _builtTextureVersion && _quad.Size != default
            && _syncedStamp == RenderStamp)
            return;
        _builtTexture = texture;
        _builtTextureVersion = texture.Version;
        _syncedStamp = RenderStamp;
        _quad.Size = new Vector2(texture.Width, texture.Height) * PixelSize;
        _quad.CenterOffset = new Vector3(Offset * PixelSize, 0f);
        _material.AlbedoTexture = texture;
        _material.AlbedoColor = Modulate;
        _material.ShadingMode = Shaded ? ShadingMode.BlinnPhong : ShadingMode.Unshaded;
        _material.DoubleSided = DoubleSided;
        _material.Transparency = AlphaCut == SpriteAlphaCut.Discard ? AlphaMode.Cutout : AlphaMode.Blend;
        _material.UvScale = new Vector2(FlipH ? -1f : 1f, FlipV ? -1f : 1f);
        _material.UvOffset = new Vector2(FlipH ? 1f : 0f, FlipV ? 1f : 0f);
    }

    private int _syncedStamp = -1;
}
