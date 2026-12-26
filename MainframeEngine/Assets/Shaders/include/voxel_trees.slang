// Trees drawn as cubes by compute (docs/worlds/voxel-trees.md; VoxelTreeRenderer, TreeVoxels in C#): the data, for the kernel
// (Voxels/VoxelTrees.vk.comp) and for the fullscreen passes that take what it left into the scene.
#pragma once

struct VoxelTree
{
    float4 row0; // the place in cubes → the world: position = place.x * row0 + place.y * row1 + place.z * row2 + row3 (xyz)
    float4 row1; // w: row0 the side of a cube in the world (m), row1 the share of the cubes that is drawn, 0 to 1
    float4 row2; // w: row2 the roughness of the bark, row3 that of the leaves
    float4 row3;
    float4 tint;         // rgb: the tree's own colour variation (ADR 0175), w: how much light shines through a leaf
    float4 translucency; // rgb: its colour, w: the exponent of its scatter
    uint4 range;         // x: the first cube, y: how many
};

// The cube of a tree at a pixel, as the kernel leaves it: the tree (from 1) and the cube in its level. 0: none.
static const uint kVoxelBits = 20u;

uint voxelId(uint tree, uint cube) { return ((tree + 1u) << kVoxelBits) | cube; }

float3 voxelPlace(uint word)
{
    return float3(float(word & 1023u), float((word >> 10u) & 1023u), float((word >> 20u) & 1023u)) + 0.5;
}

float3 voxelWorld(VoxelTree tree, float3 place)
{
    return place.x * tree.row0.xyz + place.y * tree.row1.xyz + place.z * tree.row2.xyz + tree.row3.xyz;
}

// The linear colour of a cube.
float3 voxelColor(uint word)
{
    float3 c = float3(float(word & 31u) / 31.0, float((word >> 5u) & 63u) / 63.0, float((word >> 11u) & 31u) / 31.0);
    return c * c;
}

// Its normal, in the space of the tree.
float3 voxelNormal(uint word)
{
    float2 p = float2(float((word >> 16u) & 31u), float((word >> 21u) & 31u)) * (2.0 / 31.0) - 1.0;
    float3 n = float3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
    if (n.y < 0.0)
        n.xz = (1.0 - abs(p.yx)) * float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

float voxelOcclusion(uint word) { return float((word >> 26u) & 31u) / 31.0; }

bool voxelIsLeaf(uint word) { return (word >> 31u) != 0u; }

// A number from 0 to 1 for a cube, always the same: which of them are drawn while a tree fades.
float voxelHash(uint word)
{
    uint h = word * 0x9E3779B1u;
    h = (h ^ (h >> 15u)) * 0x85EBCA77u;
    return float((h ^ (h >> 13u)) & 0xFFFFu) * (1.0 / 65536.0);
}
