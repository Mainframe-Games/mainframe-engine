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
/// The baked light probes of the world: what a <see cref="LightProbeVolume"/> draws with, without what bakes them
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
}
