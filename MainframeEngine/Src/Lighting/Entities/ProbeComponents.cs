using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Captures the scene around an entity for the surfaces in its box to reflect: what <see cref="ReflectionProbe3D"/> is for a node
/// (docs/rendering/lights-of-entities.md#probes). With a <see cref="LocalTransform"/> it belongs to the world of the tree's root, and captures once when it
/// appears and again on <see cref="Update"/>.
/// </summary>
[Component]
public struct ReflectionProbe()
{
    /// <inheritdoc cref="ReflectionProbe3D.Extents"/>
    public Vector3 Extents = new(10f);

    /// <inheritdoc cref="ReflectionProbe3D.BoxProjection"/>
    public bool BoxProjection;

    /// <inheritdoc cref="ReflectionProbe3D.BlendDistance"/>
    public float BlendDistance = 1f;

    /// <inheritdoc cref="ReflectionProbe3D.Intensity"/>
    public float Intensity = 1f;

    /// <summary>Captures again whenever the sun of the <see cref="DayCycle"/> has moved a step.</summary>
    public bool FollowsSun;

    /// <summary>Captures finished (one is six faces over six frames).</summary>
    public int CaptureCount { readonly get; internal set; }

    internal bool Updating;
    internal int Slot;

    /// <summary>Captures the scene again; a capture that is being made ends first.</summary>
    public void Update() => Updating = true;

    /// <summary>The settings of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static ReflectionProbe From(ReflectionProbe3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new ReflectionProbe
        {
            Extents = node.Extents,
            BoxProjection = node.BoxProjection,
            BlendDistance = node.BlendDistance,
            Intensity = node.Intensity,
            FollowsSun = node.UpdateMode == ReflectionProbeUpdateMode.SunStep,
        };
    }
}

/// <summary>
/// The baked light probes of the world: each stores how much of the sky it sees and the light that bounces to it, and every lit surface takes the ambient light of
/// the probes around it, so shade under a canopy is darker than an open glade and takes the colour of what surrounds it (ADR 0170). A <see cref="LightProbeBake"/> bakes them
/// (docs/rendering/lights-of-entities.md#probes). The data says where they are, so the entity needs no transform. The first entity with data is used.
/// </summary>
/// <param name="data">The bake, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct LightProbes(ResourceHandle<LightProbeData> data)
{
    /// <summary>The bake.</summary>
    public ResourceHandle<LightProbeData> Data = data;

    /// <summary>Scales the bounce light (an art control; 1 is physical).</summary>
    public float Energy = 1f;

    /// <summary>
    /// How much of the baked sky occlusion applies (an art control, Unreal's sky light occlusion strength): 1 is the bake,
    /// 0 the sky light everywhere as without a volume (the bounce still adds).
    /// </summary>
    public float SkyOcclusion = 1f;

    /// <summary>
    /// The colour of the occluded sky light that <see cref="SkyOcclusion"/> below 1 leaves (sRGB; Unreal's sky light
    /// occlusion tint): under a canopy, the light its leaves scatter in place of the blocked sky. White: the sky's own
    /// colour.
    /// </summary>
    public Color OcclusionTint = new(1f, 1f, 1f);

    /// <summary>No probes yet.</summary>
    public LightProbes()
        : this(default(ResourceHandle<LightProbeData>))
    {
    }
}

/// <summary>
/// Bakes the <see cref="LightProbes"/> of an entity from the scene around it, in a box in whose middle it stands (docs/rendering/lights-of-entities.md#baking-probes).
/// <see cref="LightProbeBakes"/> starts bakes and is told what changed. An entity without <see cref="LightProbes"/> gets them
/// with its first bake.
/// </summary>
/// <remarks>
/// A bake traces the world on the CPU, on every core (<see cref="ProbeBaker"/>): the terrain, trees as branch capsules with a grid of leaf density, <see cref="GIMode.Static"/>
/// meshes, the sun and the sky. It is for one direction of the sun; with <see cref="LightProbeBakeSettings.Relight"/> the bounce follows a <see cref="DayCycle"/> instead
/// (ADR 0300). <see cref="LightProbeData.BakeHash"/> says what it was baked from: a stale bake is still drawn until a new one replaces it.
/// </remarks>
/// <param name="settings">How it bakes; <c>default</c> for the settings of a new <see cref="LightProbeBakeSettings"/>.</param>
[Component]
public struct LightProbeBake(ResourceHandle<LightProbeBakeSettings> settings) : IEntityReferences
{
    /// <summary>How it bakes.</summary>
    public ResourceHandle<LightProbeBakeSettings> Settings = settings;

    /// <summary>The box, in metres. It does not turn with the entity.</summary>
    public Vector3 Size = new(32f, 16f, 32f);

    /// <summary>With <see cref="ProbeLayout.TerrainFollowing"/>: the entity with the <see cref="Ecs.Terrain"/> to follow; null for the first one.</summary>
    public Entity Terrain;

    /// <summary>
    /// Bakes in the background as soon as the scene is there, if the data is missing or was baked from another scene. For levels that are generated when they load.
    /// </summary>
    public bool WhenStale;

    internal int Slot; // in LightProbeBakes, from 1

    /// <summary>With the settings of a new <see cref="LightProbeBakeSettings"/>.</summary>
    public LightProbeBake()
        : this(default(ResourceHandle<LightProbeBakeSettings>))
    {
    }

    void IEntityReferences.VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Terrain);
}

/// <summary>An event: a bake in the background is done, and <paramref name="Volume"/> has it in its <see cref="LightProbes"/>.</summary>
/// <param name="Volume">The entity with the <see cref="LightProbeBake"/>.</param>
public readonly record struct LightProbesBaked(Entity Volume);

/// <summary>An event: the probes near everything that <see cref="LightProbeBakes.Invalidate(Entity, Aabb)"/> was told of are baked again.</summary>
/// <param name="Volume">The entity with the <see cref="LightProbeBake"/>.</param>
public readonly record struct LightProbesRebaked(Entity Volume);
