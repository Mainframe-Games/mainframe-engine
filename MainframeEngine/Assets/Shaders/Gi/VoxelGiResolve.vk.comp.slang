// Voxel global illumination, 2 of 4 (docs/rendering/voxel-gi.md). Mode 0: the sums of a level become its voxels, and are 0 again.
// Mode 1: the new ground of a level. Mode 2 and 3: the light on its voxels and on its ground. Mode 4: which of its bricks are empty.
#include "../include/voxel_gi.slang"

uint packLook(float3 color, float3 n, float agree, bool leaf)
{
    float3 c = sqrt(saturate(color));
    n /= max(abs(n.x) + abs(n.y) + abs(n.z), 1e-6);
    float2 o = n.y >= 0.0 ? n.xz : (1.0 - abs(n.zx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.z >= 0.0 ? 1.0 : -1.0);
    uint3 rgb = uint3(c * float3(31.0, 63.0, 31.0) + 0.5);
    uint2 oct = uint2(saturate(o * 0.5 + 0.5) * 31.0 + 0.5);
    return rgb.x | (rgb.y << 5u) | (rgb.z << 11u) | (oct.x << 16u) | (oct.y << 21u) | (uint(saturate(agree) * 31.0 + 0.5) << 26u) | (leaf ? 0x80000000u : 0u);
}

void resolve(uint index)
{
    uint at = index * 8u;
    float solid = float(giSums[at + 6u]);
    float leaves = float(giSums[at + 7u]);
    float weight = solid + leaves;
    GiVoxel voxel;
    voxel.look = 0u;
    voxel.depth = 0.0;
    voxel.light = giVoxels[giPush.level * kGiVoxels + index].light;
    if (weight > 0.0)
    {
        float3 color = float3(float(giSums[at]), float(giSums[at + 1u]), float(giSums[at + 2u])) / (weight * 255.0);
        float3 normal = float3(float(giSums[at + 3u]), float(giSums[at + 4u]), float(giSums[at + 5u])) / (weight * 127.0);
        voxel.look = packLook(color, dot(normal, normal) > 1e-6 ? normal : float3(0.0, 1.0, 0.0), length(normal), leaves > solid);
        solid /= 256.0;
        leaves /= 256.0;
        // Twigs hide little. A wall, a surface as large as a side of the voxel, hides all.
        voxel.depth = min(0.5 * (solid + leaves) + 4.0 * solid * solid, 16.0);
    }

    giVoxels[giPush.level * kGiVoxels + index] = voxel;
    for (uint i = 0u; i < 8u; i++)
        giSums[at + i] = 0;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint index = id.x;
    float4 grid = giScene[0].level[giPush.level];
    if (giPush.mode == 0u)
    {
        resolve(index);
    }
    else if (giPush.mode == 1u)
    {
        uint2 words = giNewGround[giPush.first + index];
        uint at = giPush.level * uint(kGiGround * kGiGround) + index;
        giGround[at].height = asfloat(words.x);
        giGround[at].look = words.y;
    }
    else if (giPush.mode == 4u)
    {
        int3 brick = int3(int(index) % kGiBricks.x, (int(index) / kGiBricks.x) % kGiBricks.y, int(index) / (kGiBricks.x * kGiBricks.y));
        float most = 0.0;
        for (int i = 0; i < kGiBrick * kGiBrick * kGiBrick && most <= 0.0; i++)
            most = giVoxels[giVoxelAt(giPush.level, brick * kGiBrick + int3(i % kGiBrick, (i / kGiBrick) % kGiBrick, i / (kGiBrick * kGiBrick)))].depth;
        giVoxels[giBrickAt(giPush.level, brick)].depth = most > 0.0 ? 1.0 : 0.0;
    }
    else if (giPush.mode == 2u)
    {
        uint at = giPush.level * kGiVoxels + index;
        GiVoxel voxel = giVoxels[at];
        if (voxel.depth <= 0.0)
            return;
        int3 cell = int3(int(index) % kGiCells.x, (int(index) / kGiCells.x) % kGiCells.y, int(index) / (kGiCells.x * kGiCells.y));
        float3 p = grid.xyz + (float3(cell) + 0.5) * grid.w;
        giVoxels[at].light = giPackLight(giShade(p, voxelNormal(voxel.look), voxelColor(voxel.look), voxelIsLeaf(voxel.look), giIsThin(voxel.look), grid.w, giPush.level));
    }
    else
    {
        uint at = giPush.level * uint(kGiGround * kGiGround) + index;
        GiColumn column = giGround[at];
        if (column.height <= kGiNoGround * 0.5)
            return;
        int2 cell = int2(int(index) % kGiGround, int(index) / kGiGround);
        float3 p = float3(grid.x + (float(cell.x) + 0.5) * grid.w, column.height, grid.z + (float(cell.y) + 0.5) * grid.w);
        giGround[at].light = giPackLight(giShade(p, voxelNormal(column.look), voxelColor(column.look), false, false, grid.w * 0.5, giPush.level));
    }
}
