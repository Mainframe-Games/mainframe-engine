import shallow_water;
// The second half of a step: the depths, from what crossed the edges. A cell gives away at most the water it has: its
// outflow is scaled down to that, by the same factor on both sides of each edge, so no water is made or lost.

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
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
    float gained = crossing(grid, cell - x, x, perFlux) - crossing(grid, cell, x, perFlux)
        + crossing(grid, cell - z, z, perFlux) - crossing(grid, cell, z, perFlux);
    column.x = max(column.x + gained, 0.0);
    next[grid.index(cell)] = column;
}
