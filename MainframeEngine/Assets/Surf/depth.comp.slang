import mainframe.shallow_water;
import mainframe.sea_waves;
// The second half of a step: the depths, from what crossed the edges. A cell gives away at most the water it has: its
// outflow is scaled down to that, by the same factor on both sides of each edge, so no water is made or lost.
// Foam goes where the water goes. It is made where the surface is steep and the flow runs together, as in a wave that breaks.

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
StructuredBuffer<float4> waves; // of the open sea (seaWave), those of each step after those of the one before
RWStructuredBuffer<float4> next;

/// The share of the outflow `cell` can afford.
float share(WaterGrid grid, int2 cell, float perFlux)
{
    if (!grid.contains(cell))
        return 0.0;
    float leaving = perFlux * (max(grid.flux(cell, int2(1, 0)), 0.0) + max(-grid.flux(cell - int2(1, 0), int2(1, 0)), 0.0)
        + max(grid.flux(cell, int2(0, 1)), 0.0) + max(-grid.flux(cell - int2(0, 1), int2(0, 1)), 0.0));
    float depth = grid.water[grid.index(cell)].x;
    return leaving > depth ? depth / leaving : 1.0;
}

/// The metres of depth that cross the edge from `cell` to `cell + along` in a step.
float crossing(WaterGrid grid, int2 cell, int2 along, float perFlux)
{
    float flux = grid.flux(cell, along);
    if (flux == 0.0)
        return 0.0;
    return perFlux * flux * share(grid, flux > 0.0 ? cell : cell + along, perFlux);
}

/// The foam that crosses with `crossed` metres of water: that of the cell it comes from.
float foamOf(int2 cell, int2 along, float crossed)
{
    if (crossed == 0.0)
        return 0.0;
    int2 source = crossed > 0.0 ? cell : cell + along;
    return crossed * water[source.y * push.cells + source.x].w;
}

float levelAt(WaterGrid grid, int2 cell, float other)
{
    if (!grid.contains(cell))
        return other;
    int at = grid.index(cell);
    return water[at].x < MIN_FLOW_DEPTH ? other : water[at].x + bed[at];
}

/// The foam that a second makes in `cell`, where the flow runs together by `gathering` a second.
float whipped(WaterGrid grid, int2 cell, float gathering)
{
    const float STEEP = 0.12;
    const float FAST = 0.6;
    int at = grid.index(cell);
    float level = water[at].x + bed[at];
    float2 slope = float2(levelAt(grid, cell + int2(1, 0), level) - levelAt(grid, cell - int2(1, 0), level),
        levelAt(grid, cell + int2(0, 1), level) - levelAt(grid, cell - int2(0, 1), level)) / (2.0 * push.cellSize);
    return 6.0 * smoothstep(STEEP, 3.0 * STEEP, length(slope)) * smoothstep(0.0, FAST, gathering);
}

/// The sum of the waves of the open sea. On flat ground they would be higher than the water is deep, so they are held down there.
float3 seaWaves(float2 place, float ground)
{
    float3 sum = 0.0;
    for (int i = 0; i < push.waveCount; i++)
        sum += seaWave(waves[push.firstWave + i], push.seaDepth, place);
    float most = 0.4 * max(-ground, 0.0);
    return sum * (push.allSides != 0 ? min(1.0, most / max(abs(sum.x), 1e-4)) : 1.0);
}

/// Has the water near the sea's edge follow the waves out there. What comes back from the beach fades out on the way.
float4 steered(float4 column, int2 cell)
{
    const float RATE = 6.0; // a second, at the edge
    float2 place = (float2(cell) + 0.5) * push.cellSize - 0.5 * push.cells * push.cellSize;
    int edge = push.allSides != 0 ? min(min(cell.x, cell.y), push.cells - 1 - max(cell.x, cell.y)) : cell.x;
    float away = (edge + 0.5) * push.cellSize / max(push.seaBand, 1e-6);
    if (away >= 1.0)
        return column;
    float ground = bed[cell.y * push.cells + cell.x];
    if (push.allSides != 0 && ground >= 0.0)
        return column;
    float3 wave = seaWaves(place, ground);
    float speedX = seaWaves(place + float2(0.5 * push.cellSize, 0.0), ground).y;
    float speedZ = seaWaves(place + float2(0.0, 0.5 * push.cellSize), ground).z;
    float3 sea = float3(max(wave.x - ground, 0.0), cell.x + 1 < push.cells ? speedX : 0.0, cell.y + 1 < push.cells ? speedZ : 0.0);
    float follow = 1.0 - exp(-push.step * RATE * (1.0 - away) * (1.0 - away));
    return float4(lerp(column.xyz, sea, follow), column.w * (1.0 - follow));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    WaterGrid grid = { water, bed, push.cells };
    if (!grid.contains(cell))
        return;
    float perFlux = push.step / push.cellSize;
    float4 column = water[grid.index(cell)];
    const int2 x = int2(1, 0);
    const int2 z = int2(0, 1);
    float west = crossing(grid, cell - x, x, perFlux);
    float east = crossing(grid, cell, x, perFlux);
    float north = crossing(grid, cell - z, z, perFlux);
    float south = crossing(grid, cell, z, perFlux);
    float gained = west - east + north - south;
    float soaked = bed[grid.index(cell)] > 0.0 ? push.step * push.soaking : 0.0;
    float depth = max(column.x + gained - soaked, 0.0);

    float foam = 0.0;
    if (depth > MIN_FLOW_DEPTH)
    {
        float carried = column.x * column.w + foamOf(cell - x, x, west) - foamOf(cell, x, east) + foamOf(cell - z, z, north) - foamOf(cell, z, south);
        foam = saturate(carried / depth) * exp(-push.step / push.foamLife);
        foam = saturate(foam + push.step * whipped(grid, cell, gained / (push.step * max(column.x, 0.05))) * (1.0 - foam));
    }

    column = float4(depth, column.yz, foam);
    next[grid.index(cell)] = push.seaBand > 0.0 ? steered(column, cell) : column;
}
