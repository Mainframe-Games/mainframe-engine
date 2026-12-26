// Voxel global illumination, 1 of 4 (docs/rendering/voxel-gi.md): the points of what stands in a level add their colour, normal
// and area to the voxels they are in. A group takes a block of 64 points.
#include "../include/voxel_gi.slang"

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    uint2 block = giBlocks[giPush.first + group.x];
    uint2 words = giPoints[block.y + index];
    float cover = voxelOcclusion(words.y);
    if (cover <= 0.0)
        return;
    GiInstance it = giInstances[block.x];
    float3 place = voxelPlace(words.x);
    float3 p = place.x * it.row0.xyz + place.y * it.row1.xyz + place.z * it.row2.xyz + it.row3.xyz;
    float4 grid = giScene[0].level[giPush.level];
    int3 cell = int3(floor((p - grid.xyz) / grid.w));
    if (any(cell < int3(0)) || any(cell >= kGiCells))
        return;

    float side = it.row0.w / grid.w;
    int weight = clamp(int(cover * 4.0 * side * side * 256.0 + 0.5), 1, 4096);
    float3 n = voxelNormal(words.y);
    n = normalize(n.x * it.row0.xyz + n.y * it.row1.xyz + n.z * it.row2.xyz);
    int3 color = int3(voxelColor(words.y) * 255.0 + 0.5);
    int3 normal = int3(n * 127.0);
    uint at = giVoxelAt(0u, cell) * 8u;
    InterlockedAdd(giSums[at], color.x * weight);
    InterlockedAdd(giSums[at + 1u], color.y * weight);
    InterlockedAdd(giSums[at + 2u], color.z * weight);
    InterlockedAdd(giSums[at + 3u], normal.x * weight);
    InterlockedAdd(giSums[at + 4u], normal.y * weight);
    InterlockedAdd(giSums[at + 5u], normal.z * weight);
    InterlockedAdd(giSums[at + (voxelIsLeaf(words.y) ? 7u : 6u)], weight);
}
