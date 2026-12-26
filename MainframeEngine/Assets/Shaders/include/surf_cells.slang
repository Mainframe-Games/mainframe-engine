// The cells of the simulated water of an Ecs.Surf inside an Ocean (ADR 0449, docs/worlds/surf.md#in-an-ocean), which
// Assets/Surf/share.comp.slang packs: for the water (surf_patch.slang) and the ground under it (Terrain/TerrainSplat.vk.frag.slang).
#pragma once

struct SurfSample
{
    float  share;  // 0: the ocean's own waves; 1: the simulation
    float  height; // of the surface above the sea level (m)
    float  depth;  // below 0 where the ground is higher (m)
    float2 slope;  // along world X and Z
    float  foam;   // 0..1
    float2 flow;   // world XZ (m/s)
    float  wet;    // of the ground: 1 under water, then falls to 0 as it dries
};

struct SurfCell
{
    float4 surface; // height, depth, slope along the patch's x and z
    float4 drift;   // foam, flow along x and z, wetness
};

SurfCell surfCell(StructuredBuffer<uint4> surfCells, int2 cell, int cells)
{
    cell = clamp(cell, int2(0), int2(cells - 1));
    uint4 packed = surfCells[cell.y * cells + cell.x];
    SurfCell c;
    c.surface = float4(unpackHalf2x16ToFloat(packed.x), unpackHalf2x16ToFloat(packed.y));
    c.drift = float4(unpackHalf2x16ToFloat(packed.z), unpackHalf2x16ToFloat(packed.w));
    return c;
}

// The simulation at a place (XZ relative to the render origin), blended in over grid.z metres from the patch's sides. `patch` and `grid`
// are SurfPatch.Place and .Grid.
SurfSample surfSample(StructuredBuffer<uint4> surfCells, float4 patch, float4 grid, float2 xz)
{
    SurfSample s;
    s.share = 0.0;
    s.height = 0.0;
    s.depth = 0.0;
    s.slope = float2(0.0);
    s.foam = 0.0;
    s.flow = float2(0.0);
    s.wet = 0.0;
    float size = grid.x;
    if (size <= 0.0)
        return s;
    float2 across = patch.zw; // the patch's x axis in the world; its z axis is (-across.y, across.x)
    float2 from = xz - patch.xy;
    float2 place = float2(dot(from, across), dot(from, float2(-across.y, across.x)));
    float2 inside = 0.5 * size - abs(place);
    s.share = smoothstep(0.0, grid.z, min(inside.x, inside.y));
    if (s.share <= 0.0)
        return s;

    int cells = int(grid.y);
    float2 at = (place / size + 0.5) * float(cells) - 0.5;
    int2 cell = int2(floor(at));
    float2 f = at - floor(at);
    SurfCell a = surfCell(surfCells, cell, cells);
    SurfCell b = surfCell(surfCells, cell + int2(1, 0), cells);
    SurfCell c = surfCell(surfCells, cell + int2(0, 1), cells);
    SurfCell d = surfCell(surfCells, cell + int2(1, 1), cells);
    float4 surface = lerp(lerp(a.surface, b.surface, f.x), lerp(c.surface, d.surface, f.x), f.y);
    float4 drift = lerp(lerp(a.drift, b.drift, f.x), lerp(c.drift, d.drift, f.x), f.y);
    s.height = surface.x;
    s.depth = surface.y;
    s.slope = surface.z * across + surface.w * float2(-across.y, across.x);
    s.foam = drift.x;
    s.wet = drift.w;
    s.flow = drift.y * across + drift.z * float2(-across.y, across.x);
    return s;
}
