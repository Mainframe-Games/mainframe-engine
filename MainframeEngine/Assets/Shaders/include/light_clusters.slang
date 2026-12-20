// The view's clustered lights (ADR 0306): unshadowed point and spot lights binned on the CPU (LightClusters.cs) into a
// CLUSTER_GRID_X × CLUSTER_GRID_Y × CLUSTER_GRID_Z froxel grid. x and y split the view's NDC evenly, z splits view
// depth logarithmically. Set 0 binding 11, a storage buffer read as bytes (LightClusters' remarks give the layout): a
// header, MAX_CLUSTERED_LIGHTS lights in the SpotLight layout (outerPad.y = 1 for a spot light), a record per cluster
// (offset | count << 20) and one list of 16-bit light indices. A view without clustered lights binds a header whose
// count is 0, so clusterAt returns an empty range and the shading loops add nothing.
// A fragment finds its cluster from its world position (the header's view-projection and depth row), so the shading
// functions need no screen position.
#pragma once

#include "lights_data.slang"

[[vk::binding(11, 0)]] ByteAddressBuffer clusterData;

static const uint kClusterLights  = 128u;
static const uint kClusterRecords = kClusterLights + MAX_CLUSTERED_LIGHTS * 64u;
static const uint kClusterItems   = kClusterRecords + CLUSTER_GRID_X * CLUSTER_GRID_Y * CLUSTER_GRID_Z * 4u;

float4 clusterFloat4(uint offset)
{
    return asfloat(clusterData.Load4(offset));
}

// The cluster list at worldPos: x = offset into the index list, y = how many lights.
uint2 clusterAt(float3 worldPos)
{
    if (clusterData.Load(96u) == 0u)
        return uint2(0u, 0u);
    float4 clip = worldPos.x * clusterFloat4(0u) + worldPos.y * clusterFloat4(16u) + worldPos.z * clusterFloat4(32u) + clusterFloat4(48u);
    if (clip.w <= 0.0)
        return uint2(0u, 0u);
    float2 ndc    = clip.xy / clip.w;
    float  depth  = dot(float4(worldPos, 1.0), clusterFloat4(64u));
    float4 slices = clusterFloat4(80u); // x = log2 scale, y = bias
    int x = clamp(int(floor((ndc.x * 0.5 + 0.5) * CLUSTER_GRID_X)), 0, CLUSTER_GRID_X - 1);
    int y = clamp(int(floor((ndc.y * 0.5 + 0.5) * CLUSTER_GRID_Y)), 0, CLUSTER_GRID_Y - 1);
    int z = clamp(int(floor(log2(max(depth, 1e-6)) * slices.x + slices.y)), 0, CLUSTER_GRID_Z - 1);
    uint record = clusterData.Load(kClusterRecords + uint((z * CLUSTER_GRID_Y + y) * CLUSTER_GRID_X + x) * 4u);
    return uint2(record & 0xFFFFFu, record >> 20u);
}

// The light at entry i of a cluster list (clusterAt's x + i).
SpotLight clusteredLight(uint entry)
{
    uint word  = clusterData.Load(kClusterItems + (entry >> 1u) * 4u);
    uint index = (entry & 1u) != 0u ? word >> 16u : word & 0xFFFFu;
    uint at    = kClusterLights + index * 64u;
    SpotLight l;
    l.positionRange      = clusterFloat4(at);
    l.directionIntensity = clusterFloat4(at + 16u);
    l.colorInner         = clusterFloat4(at + 32u);
    l.outerPad           = clusterFloat4(at + 48u);
    return l;
}

bool clusteredIsSpot(SpotLight l)
{
    return l.outerPad.y > 0.0;
}
