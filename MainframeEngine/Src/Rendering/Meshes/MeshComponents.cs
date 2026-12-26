namespace MainframeEngine.Ecs;

/// <summary>
/// Draws a mesh where an entity is (docs/rendering/render-world.md#entities). With a
/// <see cref="LocalTransform"/> it is drawn in the world of the tree's root, batched with everything else that has the same mesh and materials.
/// </summary>
/// <param name="mesh">The mesh, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="material">Replaces the material of every surface; <c>default</c> keeps each surface's own.</param>
[Component]
public struct MeshInstance(ResourceHandle<Mesh> mesh, ResourceHandle<Material> material = default)
{
    /// <summary>The mesh.</summary>
    public ResourceHandle<Mesh> Mesh = mesh;

    /// <summary>Replaces the material of every surface; <c>default</c>: each surface's own material.</summary>
    public ResourceHandle<Material> Material = material;

    /// <summary>
    /// Drawn over every surface after its own material, with its <see cref="MainframeEngine.Material.NextPass"/> chain: highlights, outlines. Overlay
    /// draws test depth less-or-equal, so they land exactly on the surface; they cast no shadows and are not picked.
    /// </summary>
    public ResourceHandle<Material> Overlay;

    /// <summary>
    /// Above 1 keeps finer levels of detail of the mesh's surfaces (<see cref="MeshSurface.Lods"/>) further away, below 1 drops to coarser ones
    /// sooner (G6.4).
    /// </summary>
    public float LodBias = 1f;

    /// <summary>False hides it, its shadow too.</summary>
    public bool Visible = true;

    /// <summary>Whether it casts shadows.</summary>
    public bool CastsShadows = true;

    /// <summary>
    /// Which shadow passes it casts into (ADR 0167): <see cref="MainframeEngine.ShadowCasterLod.Fine"/> skips the primary light's coarse passes (its last
    /// <see cref="DirectionalLight.CoarseCascades"/> cascades and its far shadow), <see cref="MainframeEngine.ShadowCasterLod.Coarse"/> casts into them from
    /// any distance (and into the fine ones while in range). Levels of detail use it so that far cascades and the far shadow draw cheap casters.
    /// </summary>
    public ShadowCasterLod ShadowCasterLod;

    /// <summary>Whether light probes are baked with it (docs/rendering/lights-of-entities.md#baking-probes). Give what moves <see cref="GIMode.Dynamic"/>.</summary>
    public GIMode GIMode = GIMode.Static;

    /// <summary>The entity's place in <see cref="EntityMeshes"/>, from 1. A copy of the component does not share it.</summary>
    [NoStateHash] // only where there is a renderer
    internal int Slot;

    /// <summary>No mesh yet.</summary>
    public MeshInstance()
        : this(default(ResourceHandle<Mesh>))
    {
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
/// Draws a <see cref="MultiMesh"/> where an entity is: many copies of one mesh in one draw, as grass or rubble, which nothing moves or asks one by one (docs/rendering/render-world.md#multimeshes). It is culled as a whole. For things that live their own lives, give each an
/// entity with a <see cref="MeshInstance"/>, which are drawn together too.
/// </summary>
/// <param name="instances">The mesh and where its copies are, from the entity.</param>
/// <param name="material">Replaces the material of every surface; <c>default</c> keeps each surface's own.</param>
[Component]
public struct MultiMeshInstance(ResourceHandle<MultiMesh> instances, ResourceHandle<Material> material = default)
{
    /// <summary>The mesh and where its copies are, from the entity. A change to the resource shows in the next frame.</summary>
    public ResourceHandle<MultiMesh> Instances = instances;

    /// <inheritdoc cref="MeshInstance.Material"/>
    public ResourceHandle<Material> Material = material;

    /// <inheritdoc cref="MeshInstance.Overlay"/>
    public ResourceHandle<Material> Overlay;

    /// <inheritdoc cref="MeshInstance.LodBias"/>
    public float LodBias = 1f;

    /// <summary>False hides it, its shadow too.</summary>
    public bool Visible = true;

    /// <summary>Whether it casts shadows.</summary>
    public bool CastsShadows = true;

    /// <inheritdoc cref="MeshInstance.ShadowCasterLod"/>
    public ShadowCasterLod ShadowCasterLod;

    /// <inheritdoc cref="MeshInstance.GIMode"/>
    public GIMode GIMode = GIMode.Static;

    [NoStateHash]
    internal int Slot; // in EntityMultiMeshes, from 1

    /// <summary>Nothing to draw yet.</summary>
    public MultiMeshInstance()
        : this(default(ResourceHandle<MultiMesh>))
    {
    }
}

/// <summary>
/// The distances from the camera between which an entity's <see cref="MeshInstance"/> or <see cref="MultiMeshInstance"/> is drawn. Without one it is drawn at any.
/// With a margin it dithers in and out over ±the margin around that end, in the scene, the depth prepass and the shadow maps (TAA turns the dither into a fade).
/// Only <see cref="StandardMaterial3D"/> surfaces do: multimeshes, foliage, terrain, water, impostors and spatial shaders switch at the outer edges of the bands.
/// </summary>
/// <param name="begin">Where it starts; 0 for no lower bound.</param>
/// <param name="end">Where it ends; 0 for no upper bound.</param>
[Component]
public struct VisibilityRange(float begin, float end)
{
    /// <summary>Distance from the camera to the centre of the world bounds below which it is not drawn, nor its shadow; 0: no lower bound.</summary>
    public float Begin = begin;

    /// <summary>Distance from which it is no longer drawn; 0: no upper bound.</summary>
    public float End = end;

    /// <summary>Half the width of the band around <see cref="Begin"/> in which it dithers in; 0 switches in one frame.</summary>
    public float BeginMargin;

    /// <summary>
    /// Half the width of the band around <see cref="End"/> in which it dithers out; 0 switches in one frame. A stand-in whose <see cref="Begin"/> and
    /// margin match fills exactly the pixels this one leaves, when the centres of their bounds are at the same distance.
    /// </summary>
    public float EndMargin;

    internal readonly bool Fades => (Begin > 0f && BeginMargin > 0f) || (End > 0f && EndMargin > 0f);

    internal readonly System.Numerics.Vector2 FadeAt(float distance) => Fade(distance, Begin, End, BeginMargin, EndMargin);

    /// <summary>Whether <paramref name="distance"/> lies in [<paramref name="begin"/>, <paramref name="end"/>), a bound of 0 (or less) being open.</summary>
    internal static bool Holds(float distance, float begin, float end) => (begin <= 0f || distance >= begin) && (end <= 0f || distance < end);

    /// <summary>
    /// The fade of an instance at <paramref name="distance"/> with fade bands of ±<paramref name="beginMargin"/> around
    /// <paramref name="begin"/> and ±<paramref name="endMargin"/> around <paramref name="end"/> (a bound or margin of 0
    /// has no band): a fragment whose dither threshold <c>t</c> (0..1) satisfies <c>t &lt; X &amp;&amp; t ≥ Y</c> is
    /// drawn, so (1, 0) draws it whole. The incoming and outgoing instances at one distance keep complementary pixels
    /// (<c>include/visibility_fade.slang</c>, as the foliage cross-fade, ADR 0172).
    /// </summary>
    internal static System.Numerics.Vector2 Fade(float distance, float begin, float end, float beginMargin, float endMargin)
    {
        var fadeIn = begin > 0f && beginMargin > 0f ? Math.Clamp((distance - (begin - beginMargin)) / (2f * beginMargin), 0f, 1f) : 1f;
        var fadeOut = end > 0f && endMargin > 0f ? Math.Clamp((distance - (end - endMargin)) / (2f * endMargin), 0f, 1f) : 0f;
        return new System.Numerics.Vector2(fadeIn, fadeOut);
    }

    /// <summary>How much of an instance is there at <paramref name="distance"/>, 0 to 1, with bands of ±<paramref name="margin"/> around both bounds.</summary>
    internal static float Share(float distance, float begin, float end, float margin)
    {
        if (margin <= 0f)
            return Holds(distance, begin, end) ? 1f : 0f;
        var fade = Fade(distance, begin, end, margin, margin);
        return fade.X - fade.Y;
    }

    /// <summary>For the render world, without what comes from the instance: the begin and end pushed out by their margins.</summary>
    internal readonly RenderRange ToRenderRange() => new()
    {
        Begin = MathF.Max(Begin - MathF.Max(BeginMargin, 0f), 0f),
        End = End > 0f ? End + MathF.Max(EndMargin, 0f) : 0f,
        WholeBegin = Begin > 0f && BeginMargin > 0f ? Begin + BeginMargin : 0f,
        WholeEnd = End > 0f && EndMargin > 0f ? End - EndMargin : float.PositiveInfinity,
    };
}
