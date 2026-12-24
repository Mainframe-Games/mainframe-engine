namespace MainframeEngine.Ecs;

/// <summary>
/// Draws a mesh where an entity is: what <see cref="MeshInstance3D"/> is for a node (docs/rendering/render-world.md#entities). With a
/// <see cref="LocalTransform"/> it is drawn in the world of the tree's root, batched with everything else that has the same mesh and materials.
/// </summary>
/// <param name="mesh">The mesh, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="material">Replaces the material of every surface; <c>default</c> keeps each surface's own.</param>
[Component]
public struct MeshInstance(ResourceHandle<Mesh> mesh, ResourceHandle<Material> material = default)
{
    /// <summary>The mesh.</summary>
    public ResourceHandle<Mesh> Mesh = mesh;

    /// <inheritdoc cref="GeometryInstance3D.MaterialOverride"/>
    public ResourceHandle<Material> Material = material;

    /// <inheritdoc cref="GeometryInstance3D.MaterialOverlay"/>
    public ResourceHandle<Material> Overlay;

    /// <inheritdoc cref="GeometryInstance3D.LodBias"/>
    public float LodBias = 1f;

    /// <summary>False hides it, its shadow too.</summary>
    public bool Visible = true;

    /// <summary>Whether it casts shadows.</summary>
    public bool CastsShadows = true;

    /// <inheritdoc cref="GeometryInstance3D.ShadowCasterLod"/>
    public ShadowCasterLod ShadowCasterLod;

    /// <summary>Whether light probes are baked with it (docs/rendering/lights-of-entities.md#baking-probes). Give what moves <see cref="GIMode.Dynamic"/>.</summary>
    public GIMode GIMode = GIMode.Static;

    /// <summary>The entity's place in <see cref="EntityMeshes"/>, from 1. A copy of the component does not share it.</summary>
    internal int Slot;

    /// <summary>No mesh yet.</summary>
    public MeshInstance()
        : this(default(ResourceHandle<Mesh>))
    {
    }

    /// <summary>What <paramref name="node"/> draws, without a skeleton.</summary>
    /// <param name="node">The node.</param>
    /// <exception cref="ArgumentException">It has no mesh.</exception>
    public static MeshInstance From(MeshInstance3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new MeshInstance(ResourceHandle.Of(node.Mesh ?? throw new ArgumentException("The node has no mesh.", nameof(node))),
            node.MaterialOverride is { } material ? ResourceHandle.Of(material) : default)
        {
            Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
            LodBias = node.LodBias,
            Visible = node.Visible,
            CastsShadows = node.CastShadows,
            ShadowCasterLod = node.ShadowCasterLod,
            GIMode = node.GIMode,
        };
    }

    /// <summary>What <paramref name="node"/> draws: a <see cref="QuadMesh"/> with a material of its own. For many of the same, keep one and use it again.</summary>
    /// <param name="node">The node. One that faces the camera needs a <see cref="FacesCamera"/> besides.</param>
    /// <exception cref="ArgumentException">It has no texture.</exception>
    public static MeshInstance From(Sprite3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var quad = node.GetRenderMesh() ?? throw new ArgumentException("The node has no texture.", nameof(node));
        return new MeshInstance(ResourceHandle.Of(quad), ResourceHandle.Of(node.GetRenderMaterial(quad, 0)))
        {
            Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
            LodBias = node.LodBias,
            Visible = node.Visible,
            CastsShadows = node.CastShadows,
            ShadowCasterLod = node.ShadowCasterLod,
            GIMode = node.GIMode,
        };
    }
}

/// <summary>
/// Turns an entity's <see cref="MeshInstance"/> to every camera that sees it, for flat things such as a flame, an icon or a tree far away
/// (docs/rendering/render-world.md#billboards). Its place and size count, and how it is turned does not. Each is a draw of its own.
/// </summary>
/// <param name="mode">How it turns.</param>
[Component]
public struct FacesCamera(BillboardMode mode)
{
    /// <summary>How it turns.</summary>
    public BillboardMode Mode = mode;

    /// <summary>All the way.</summary>
    public FacesCamera()
        : this(BillboardMode.Enabled)
    {
    }
}

/// <summary>
/// Draws a <see cref="MultiMesh"/> where an entity is: many copies of one mesh in one draw, as grass or rubble, which nothing moves or asks one by one. What
/// <see cref="MultiMeshInstance3D"/> is for a node (docs/rendering/render-world.md#multimeshes). It is culled as a whole. For things that live their own lives, give each an
/// entity with a <see cref="MeshInstance"/>, which are drawn together too.
/// </summary>
/// <param name="instances">The mesh and where its copies are, from the entity.</param>
/// <param name="material">Replaces the material of every surface; <c>default</c> keeps each surface's own.</param>
[Component]
public struct MultiMeshInstance(ResourceHandle<MultiMesh> instances, ResourceHandle<Material> material = default)
{
    /// <summary>The mesh and where its copies are, from the entity. A change to the resource shows in the next frame.</summary>
    public ResourceHandle<MultiMesh> Instances = instances;

    /// <inheritdoc cref="GeometryInstance3D.MaterialOverride"/>
    public ResourceHandle<Material> Material = material;

    /// <inheritdoc cref="GeometryInstance3D.MaterialOverlay"/>
    public ResourceHandle<Material> Overlay;

    /// <inheritdoc cref="GeometryInstance3D.LodBias"/>
    public float LodBias = 1f;

    /// <summary>False hides it, its shadow too.</summary>
    public bool Visible = true;

    /// <summary>Whether it casts shadows.</summary>
    public bool CastsShadows = true;

    /// <inheritdoc cref="GeometryInstance3D.ShadowCasterLod"/>
    public ShadowCasterLod ShadowCasterLod;

    /// <inheritdoc cref="MeshInstance.GIMode"/>
    public GIMode GIMode = GIMode.Static;

    internal int Slot; // in EntityMultiMeshes, from 1

    /// <summary>Nothing to draw yet.</summary>
    public MultiMeshInstance()
        : this(default(ResourceHandle<MultiMesh>))
    {
    }

    /// <summary>What <paramref name="node"/> draws.</summary>
    /// <param name="node">The node.</param>
    /// <exception cref="ArgumentException">It has no multimesh.</exception>
    public static MultiMeshInstance From(MultiMeshInstance3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new MultiMeshInstance(ResourceHandle.Of(node.Multimesh ?? throw new ArgumentException("The node has no multimesh.", nameof(node))),
            node.MaterialOverride is { } material ? ResourceHandle.Of(material) : default)
        {
            Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
            LodBias = node.LodBias,
            Visible = node.Visible,
            CastsShadows = node.CastShadows,
            ShadowCasterLod = node.ShadowCasterLod,
            GIMode = node.GIMode,
        };
    }
}

/// <summary>
/// The distances from the camera between which an entity's <see cref="MeshInstance"/> or <see cref="MultiMeshInstance"/> is drawn. Without one it is drawn at any. A multimesh does not dither.
/// </summary>
/// <param name="begin">Where it starts; 0 for no lower bound.</param>
/// <param name="end">Where it ends; 0 for no upper bound.</param>
[Component]
public struct VisibilityRange(float begin, float end)
{
    /// <inheritdoc cref="GeometryInstance3D.VisibilityRangeBegin"/>
    public float Begin = begin;

    /// <inheritdoc cref="GeometryInstance3D.VisibilityRangeEnd"/>
    public float End = end;

    /// <summary>Half the width of the band around <see cref="Begin"/> in which it dithers in; 0 switches in one frame.</summary>
    public float BeginMargin;

    /// <summary>Half the width of the band around <see cref="End"/> in which it dithers out; 0 switches in one frame.</summary>
    public float EndMargin;

    /// <summary>The range of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static VisibilityRange From(GeometryInstance3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var fades = node.VisibilityRangeFadeMode == VisibilityRangeFadeMode.Self;
        return new VisibilityRange(node.VisibilityRangeBegin, node.VisibilityRangeEnd)
        {
            BeginMargin = fades ? node.VisibilityRangeBeginMargin : 0f,
            EndMargin = fades ? node.VisibilityRangeEndMargin : 0f,
        };
    }

    internal readonly bool Fades => (Begin > 0f && BeginMargin > 0f) || (End > 0f && EndMargin > 0f);

    internal readonly System.Numerics.Vector2 FadeAt(float distance) => GeometryInstance3D.VisibilityFade(distance, Begin, End, BeginMargin, EndMargin);

    /// <summary>As <see cref="GeometryInstance3D.GetRenderRange"/>, without what comes from the instance.</summary>
    internal readonly RenderRange ToRenderRange() => new()
    {
        Begin = MathF.Max(Begin - MathF.Max(BeginMargin, 0f), 0f),
        End = End > 0f ? End + MathF.Max(EndMargin, 0f) : 0f,
        WholeBegin = Begin > 0f && BeginMargin > 0f ? Begin + BeginMargin : 0f,
        WholeEnd = End > 0f && EndMargin > 0f ? End - EndMargin : float.PositiveInfinity,
    };
}
