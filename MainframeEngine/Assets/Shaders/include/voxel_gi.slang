// Voxel global illumination (docs/rendering/voxel-gi.md; VoxelGiRenderer in C#): what its kernels share. The world around the
// camera as five grids of voxels, each twice as coarse as the one before; the ground as a height and a colour per column; and
// three grids of light probes. Everything is in buffers, relative to the render origin.
#pragma once

#include "voxel_trees.slang"

static const uint kGiLevels = 5u;
static const int3 kGiCells = int3(64, 32, 64);
static const uint kGiVoxels = 131072u; // of a level
static const int kGiBrick = 4;           // voxels along a side of a brick: a ray crosses an empty one in a step
static const int3 kGiBricks = int3(16, 8, 16);
static const uint kGiLevelBricks = 2048u; // of a level; behind the voxels in giVoxels, depth = 1 where there is something
static const int kGiGround = 64;       // columns of a level, along x and z
static const uint kGiCascades = 3u;
static const int kGiProbes = 48;       // of a cascade, along x and z
static const int kGiLayers = 8;
static const uint kGiCascadeProbes = 18432u;
static const float kGiNoGround = -1e9;
static const float kGiPi = 3.14159265359;

struct GiScene
{
    float4 level[5];       // xyz = the corner of voxel (0, 0, 0), w = the side of a voxel (m)
    float4 cascade[3];     // xyz = probe (0, 0, 0), w = metres between probes
    int4 cascadeCell[3];   // xyz = where probe (0, 0, 0) is in the buffer, which wraps around
    int4 cascadeKey[3];    // xyz = its place in the world, in probes
    float4 sun;            // xyz = towards the sun, w = 1 with a ground
    float4 sunColor;       // rgb = its light on a surface that faces it
    float4 sky[4];         // the sky's light as SH L1: rgb of c0, c1.x, c1.y, c1.z
    float4 layers0;        // with a ground: heights of the layers above it (m)
    float4 layers1;
    uint4 frame;           // x = a number that changes each frame, y = 1 when nothing of the last frames counts
};

struct GiVoxel
{
    uint look;     // colour and normal as a cube of a tree has them (voxel_trees.slang), the last bit: leaves
    float depth;   // the optical depth across it
    uint light;    // what it gives off (giPackLight)
};

struct GiColumn
{
    float height;
    uint look;
    uint light;
};

struct GiProbe
{
    uint2 sky;     // SH L1 as four half floats, as the slabs of probes.slang
    uint2 red;
    uint2 green;
    uint2 blue;
    uint key;      // which place in the world it is for (giProbeKey)
    uint age;      // how often it was traced; the last bit: it is inside of something (kGiInside)
};

struct GiInstance
{
    float4 row0;   // the place in points -> the world, as a VoxelTree
    float4 row1;
    float4 row2;
    float4 row3;   // row0.w = the side of a point (m)
};

struct GiPush
{
    uint level;
    uint first;    // of its blocks of points
    uint mode;
    uint stride;
};

[[vk::binding(0, 0)]] StructuredBuffer<GiScene> giScene;
[[vk::binding(1, 0)]] StructuredBuffer<uint2> giPoints;
[[vk::binding(2, 0)]] StructuredBuffer<GiInstance> giInstances;
[[vk::binding(3, 0)]] StructuredBuffer<uint2> giBlocks;     // x = its instance, y = its first point: 64 points each
[[vk::binding(4, 0)]] RWStructuredBuffer<int> giSums;       // of the level in work, 8 a voxel
[[vk::binding(5, 0)]] RWStructuredBuffer<GiVoxel> giVoxels;
[[vk::binding(6, 0)]] RWStructuredBuffer<GiColumn> giGround;
[[vk::binding(7, 0)]] StructuredBuffer<uint2> giNewGround;  // x = height (float), y = look
[[vk::binding(8, 0)]] RWStructuredBuffer<GiProbe> giProbes;
[[vk::binding(9, 0)]] StructuredBuffer<float> giProbeGround; // the ground under every column of probes
[[vk::binding(10, 0)]] [[vk::image_format("rgba16f")]] RWTexture3D<float4> giVolume;
[[vk::push_constant]] GiPush giPush;

// Light as three 9-bit mantissas with one exponent.
uint giPackLight(float3 light)
{
    light = clamp(light, 0.0, 60000.0);
    float most = max(max(light.x, light.y), max(light.z, 1e-6));
    int exponent = clamp(int(floor(log2(most))) + 1, -15, 16);
    uint3 m = uint3(min(light * exp2(float(9 - exponent)) + 0.5, 511.0));
    return m.x | (m.y << 9u) | (m.z << 18u) | (uint(exponent + 15) << 27u);
}

float3 giLight(uint word)
{
    return float3(float(word & 511u), float((word >> 9u) & 511u), float((word >> 18u) & 511u)) * exp2(float(int(word >> 27u) - 15 - 9));
}

float4 giHalves(uint2 words) { return float4(unpackHalf2x16ToFloat(words.x), unpackHalf2x16ToFloat(words.y)); }

uint2 giPackHalves(float4 v) { return uint2(packHalf2x16(v.xy), packHalf2x16(v.zw)); }

uint giVoxelAt(uint level, int3 cell)
{
    return level * kGiVoxels + uint((cell.z * kGiCells.y + cell.y) * kGiCells.x + cell.x);
}

uint giBrickAt(uint level, int3 brick)
{
    return kGiLevels * kGiVoxels + level * kGiLevelBricks + uint((brick.z * kGiBricks.y + brick.y) * kGiBricks.x + brick.x);
}

uint giColumnAt(uint level, int2 cell)
{
    cell = clamp(cell, int2(0), int2(kGiGround - 1));
    return level * uint(kGiGround * kGiGround) + uint(cell.y * kGiGround + cell.x);
}

bool giInside(uint level, float3 p)
{
    float4 grid = giScene[0].level[level];
    float3 c = (p - grid.xyz) / grid.w;
    return all(c >= float3(0.0)) && all(c < float3(kGiCells));
}

// Whether surfaces in the voxel face opposite ways: a thin wall, a trunk. What voxelOcclusion is for a tree is how much its
// normals agree here.
bool giIsThin(uint look) { return voxelOcclusion(look) < 0.5; }

// Whether a level's columns reach p. The ground goes on above and below the voxels.
bool giOverGround(uint level, float3 p)
{
    float4 grid = giScene[0].level[level];
    float2 c = (p.xz - grid.xz) / grid.w;
    return all(c >= float2(0.0)) && all(c < float2(float(kGiGround)));
}

float giGroundHeight(uint level, float2 xz)
{
    float4 grid = giScene[0].level[level];
    float2 c = (xz - grid.xz) / grid.w - 0.5;
    int2 i = int2(floor(c));
    float2 f = c - float2(i);
    float a = lerp(giGround[giColumnAt(level, i)].height, giGround[giColumnAt(level, i + int2(1, 0))].height, f.x);
    float b = lerp(giGround[giColumnAt(level, i + int2(0, 1))].height, giGround[giColumnAt(level, i + int2(1, 1))].height, f.x);
    return lerp(a, b, f.y);
}

struct GiRay
{
    float3 light;   // what it met gives off
    float through;  // the share that met nothing
    bool behind;    // it met the back of something first
};

// Walks from o along d. The grid gets coarser with the distance times `spread`, and so do the steps.
GiRay giTrace(float3 o, float3 d, float start, float spread, uint finest)
{
    GiRay ray;
    ray.light = float3(0.0);
    ray.through = 1.0;
    ray.behind = false;
    bool ground = giScene[0].sun.w > 0.5;
    float t = start;
    uint level = finest;
    for (int i = 0; i < 72 && ray.through > 0.05; i++)
    {
        float3 p = o + d * t;
        while (level + 1u < kGiLevels && giScene[0].level[level].w < t * spread)
            level++;
        while (level < kGiLevels && !giInside(level, p))
            level++;
        if (level >= kGiLevels)
        {
            level = kGiLevels - 1u; // above and below the voxels there is still the ground
            if (!ground || !giOverGround(level, p))
                break;
        }

        float4 grid = giScene[0].level[level];
        float above = 1e9;
        if (ground)
        {
            // The column it is over, and between columns only near the ground.
            above = p.y - giGround[giColumnAt(level, int2(floor((p.xz - grid.xz) / grid.w)))].height;
            if (above < 4.0 * grid.w)
                above = p.y - giGroundHeight(level, p.xz);
        }

        if (above < 0.0)
        {
            ray.light += ray.through * giLight(giGround[giColumnAt(level, int2(floor((p.xz - grid.xz) / grid.w)))].light);
            ray.through = 0.0;
            break;
        }

        float advance = grid.w;
        int3 cell = int3(floor((p - grid.xyz) / grid.w));
        if (all(cell >= int3(0)) && all(cell < kGiCells))
        {
            int3 brick = cell / kGiBrick;
            if (giVoxels[giBrickAt(level, brick)].depth <= 0.0)
            {
                // To the far side of the brick, but only half as far as the ground is below.
                float3 low = grid.xyz + float3(brick * kGiBrick) * grid.w;
                float3 far = select(d >= float3(0.0), low + float(kGiBrick) * grid.w, low);
                float3 leave = (far - p) / select(abs(d) < float3(1e-5), float3(1e-5), d);
                leave = select(abs(d) < float3(1e-5), float3(1e9), leave);
                t += max(advance, min(min(min(leave.x, leave.y), leave.z) + 0.05 * grid.w, above * 0.5));
                continue;
            }

            GiVoxel voxel = giVoxels[giVoxelAt(level, cell)];
            if (voxel.depth > 0.0)
            {
                float hidden = 1.0 - exp(-voxel.depth * 0.75);
                bool leaf = (voxel.look >> 31u) != 0u;
                float faces = 1.0;
                if (!leaf && giIsThin(voxel.look))
                {
                    faces = saturate(0.3 - dot(d, giScene[0].sun.xyz)); // a wall with both sides in the voxel: most of its light is on the sunny one
                }
                else if (!leaf && dot(voxelNormal(voxel.look), d) > 0.3)
                {
                    faces = 0.0; // the back of a wall
                    ray.behind = ray.behind || ray.through * hidden > 0.5;
                }

                ray.light += ray.through * hidden * faces * giLight(voxel.light);
                ray.through *= 1.0 - hidden;
            }
        }

        t += advance;
    }

    if (ray.through <= 0.05)
        ray.through = 0.0;
    return ray;
}

uint giProbeAt(uint cascade, int3 probe)
{
    int3 size = int3(kGiProbes, kGiLayers, kGiProbes);
    int3 at = (probe + giScene[0].cascadeCell[cascade].xyz) % size;
    return cascade * kGiCascadeProbes + uint((at.z * kGiLayers + at.y) * kGiProbes + at.x);
}

uint giProbeKey(uint cascade, int3 probe)
{
    uint3 k = uint3(probe + giScene[0].cascadeKey[cascade].xyz);
    return ((k.x * 73856093u) ^ (k.y * 19349663u) ^ (k.z * 83492791u)) | 1u;
}

static const uint kGiInside = 0x80000000u;

float giLayerHeight(int layer)
{
    return layer < 4 ? giScene[0].layers0[layer] : giScene[0].layers1[layer - 4];
}

float3 giProbePosition(uint cascade, int3 probe)
{
    float4 grid = giScene[0].cascade[cascade];
    float3 p = grid.xyz + float3(probe) * grid.w;
    if (giScene[0].sun.w > 0.5)
        p.y = giProbeGround[cascade * uint(kGiProbes * kGiProbes) + uint(probe.z * kGiProbes + probe.x)] + giLayerHeight(probe.y);
    return p;
}

// The probe nearest to p in the finest cascade that has one: -1 without.
int giNearestProbe(float3 p)
{
    for (uint c = 0u; c < kGiCascades; c++)
    {
        float4 grid = giScene[0].cascade[c];
        int3 probe = int3(floor((p - grid.xyz) / grid.w + 0.5));
        if (any(probe.xz < int2(0)) || any(probe.xz >= int2(kGiProbes)))
            continue;
        if (giScene[0].sun.w > 0.5)
        {
            float height = p.y - giProbeGround[c * uint(kGiProbes * kGiProbes) + uint(probe.z * kGiProbes + probe.x)];
            probe.y = 0;
            for (int i = 1; i < kGiLayers; i++)
                if (height > 0.5 * (giLayerHeight(i - 1) + giLayerHeight(i)))
                    probe.y = i;
        }
        else if (probe.y < 0 || probe.y >= kGiLayers)
        {
            continue;
        }

        uint at = giProbeAt(c, probe);
        if (giProbes[at].key == giProbeKey(c, probe) && giProbes[at].age > 0u && giProbes[at].age < kGiInside)
            return int(at);
    }

    return -1;
}

static const float kGiY0 = 0.282094792;
static const float kGiY1 = 0.488602512;
static const float kGiA1Y1 = 0.325735008;

// The sky's and the bounced light on a surface at p that faces n.
float3 giAmbient(float3 p, float3 n)
{
    float3 sky = max(kGiY0 * giScene[0].sky[0].rgb + kGiA1Y1 * (n.x * giScene[0].sky[1].rgb + n.y * giScene[0].sky[2].rgb + n.z * giScene[0].sky[3].rgb), 0.0);
    int at = giNearestProbe(p);
    if (at < 0)
        return sky * (0.5 + 0.5 * n.y);
    GiProbe probe = giProbes[at];
    float4 lobe = float4(kGiY0, kGiA1Y1 * n);
    float3 bounce = max(float3(dot(giHalves(probe.red), lobe), dot(giHalves(probe.green), lobe), dot(giHalves(probe.blue), lobe)), 0.0);
    return sky * saturate(dot(giHalves(probe.sky), lobe)) + bounce;
}

// What a surface gives off: its colour times all the light on it.
float3 giShade(float3 p, float3 n, float3 albedo, bool leaf, bool thin, float side, uint level)
{
    float3 toSun = giScene[0].sun.xyz;
    float facing = leaf || thin ? 0.5 : saturate(dot(n, toSun));
    float3 light = giAmbient(p + n * side, n);
    if (facing > 0.0 && any(giScene[0].sunColor.rgb > 0.0))
        light += giScene[0].sunColor.rgb * facing * giTrace(p + n * side * 0.75, toSun, side, 0.02, level).through;
    return light * albedo;
}
