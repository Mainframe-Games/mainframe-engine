using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Light probes around the camera that are worked out while the game runs, on the GPU (docs/rendering/voxel-gi.md, ADR 0448): rays from them go through a coarse copy of the
/// world in voxels, which the sun and the sky light. So shade under trees and the light that bounces from the ground follow the time of day, and what is built or felled, with nothing
/// to bake, in a world of any size. The entity needs no transform. The first entity with one is used, instead of the world's <see cref="LightProbes"/>.
/// </summary>
[Component]
public struct VoxelGi
{
    /// <summary>Scales the bounced light (an art control; 1 is physical).</summary>
    public float Energy = 1f;

    /// <inheritdoc cref="LightProbes.SkyOcclusion"/>
    public float SkyOcclusion = 1f;

    /// <inheritdoc cref="LightProbes.OcclusionTint"/>
    public Color OcclusionTint = new(1f, 1f, 1f);

    /// <summary>All that is physical.</summary>
    public VoxelGi()
    {
    }
}
