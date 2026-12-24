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
/// The baked light probes of the world: what a <see cref="LightProbeVolume"/> draws with; a <see cref="LightProbeBake"/> bakes them
/// (docs/rendering/lights-of-entities.md#probes). The data says where they are, so the entity needs no transform. A visible volume of a node goes first, then the
/// first entity with data.
/// </summary>
/// <param name="data">The bake, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct LightProbes(ResourceHandle<LightProbeData> data)
{
    /// <summary>The bake.</summary>
    public ResourceHandle<LightProbeData> Data = data;

    /// <inheritdoc cref="LightProbeVolume.Energy"/>
    public float Energy = 1f;

    /// <inheritdoc cref="LightProbeVolume.SkyOcclusion"/>
    public float SkyOcclusion = 1f;

    /// <inheritdoc cref="LightProbeVolume.OcclusionTint"/>
    public Color OcclusionTint = new(1f, 1f, 1f);

    /// <summary>No probes yet.</summary>
    public LightProbes()
        : this(default(ResourceHandle<LightProbeData>))
    {
    }

    /// <summary>What <paramref name="node"/> draws with.</summary>
    /// <param name="node">The node.</param>
    public static LightProbes From(LightProbeVolume node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var tint = node.OcclusionTint;
        return new LightProbes(node.Data is { } data ? ResourceHandle.Of(data) : default)
        {
            Energy = node.Energy,
            SkyOcclusion = node.SkyOcclusion,
            OcclusionTint = new Color(tint.R / 255f, tint.G / 255f, tint.B / 255f),
        };
    }
}

/// <summary>
/// Bakes the <see cref="LightProbes"/> of an entity from the scene around it, in a box in whose middle it stands (docs/rendering/lights-of-entities.md#baking-probes): what a
/// <see cref="LightProbeVolume"/> does for a node. <see cref="LightProbeBakes"/> starts bakes and is told what changed. An entity without <see cref="LightProbes"/> gets them
/// with its first bake.
/// </summary>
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

    /// <summary>What <paramref name="node"/> bakes, without the terrain it names.</summary>
    /// <param name="node">The node.</param>
    public static LightProbeBake From(LightProbeVolume node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new LightProbeBake(ResourceHandle.Of(node.BakeSettings)) { Size = node.Size, WhenStale = node.BakeWhenStale };
    }

    void IEntityReferences.VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Terrain);
}

/// <summary>An event: a bake in the background is done, and <paramref name="Volume"/> has it in its <see cref="LightProbes"/>.</summary>
/// <param name="Volume">The entity with the <see cref="LightProbeBake"/>.</param>
public readonly record struct LightProbesBaked(Entity Volume);

/// <summary>An event: the probes near everything that <see cref="LightProbeBakes.Invalidate(Entity, Aabb)"/> was told of are baked again.</summary>
/// <param name="Volume">The entity with the <see cref="LightProbeBake"/>.</param>
public readonly record struct LightProbesRebaked(Entity Volume);
