// The simulated water of an Ecs.Surf inside an Ocean (ADR 0449, docs/worlds/surf.md#in-an-ocean): binding 2 of the water-scene set holds
// its cells (Assets/Surf/share.comp.slang packs them) and behind them the coarse ground around it, the push block their places. A
// buffer and not textures: the water-scene fragment stage already has the 16 sampled images that MoltenVK allows.
#pragma once

#include "ocean_waves.slang"
#include "water_scene.slang"
#include "surf_cells.slang"

[[vk::binding(2, 3)]] StructuredBuffer<uint4> surfCells;

SurfSample surfAt(float2 xz)
{
    return surfSample(surfCells, waterScene.surfPlace, waterScene.surfGrid, xz);
}

float surfBedAt(int2 at)
{
    int2 cells = int2(int(waterScene.surfGrid.y), int(waterScene.surfBed.w));
    int index = at.y * cells.y + at.x;
    return asfloat(surfCells[cells.x * cells.x + index / 4][index % 4]);
}

// Where the simulation says that there is no water. Its shoreline is a little ragged, as the sand is.
bool surfIsDry(SurfSample surf, float2 xz)
{
    return surf.share >= 1.0 && surf.depth < 0.002 + 0.012 * waterRough(originToWorldXZ(xz) * 3.1);
}

// The ground of the terrain, in metres above the still sea (x), and how far that is known here (y, 0 to 1).
float2 surfGround(float2 xz)
{
    float4 bed = waterScene.surfBed;
    float2 at = (xz - bed.xy) * bed.z;
    float2 inside = min(at, bed.w - 1.0 - at);
    float known = bed.w > 0.0 ? smoothstep(0.0, 12.0, min(inside.x, inside.y)) : 0.0;
    if (known <= 0.0)
        return float2(0.0);
    int2 cell = int2(at);
    float2 f = at - float2(cell);
    float height = lerp(lerp(surfBedAt(cell), surfBedAt(cell + int2(1, 0)), f.x), lerp(surfBedAt(cell + int2(0, 1)), surfBedAt(cell + int2(1, 1)), f.x), f.y);
    return float2(height, known);
}
