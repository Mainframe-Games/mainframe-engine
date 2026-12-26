import mainframe.shallow_water;
// The first half of a step: the speeds through the edges, from the slope of the surface, what the flow carries along and
// the friction with the bed.

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
RWStructuredBuffer<float4> next;

float speedAt(WaterGrid grid, int2 cell, int2 along)
{
    if (!grid.contains(cell))
        return 0.0;
    float4 column = grid.water[grid.index(cell)];
    return along.x != 0 ? column.y : column.z;
}

/// The new speed through the edge from `cell` to `cell + along`.
float flow(WaterGrid grid, int2 cell, int2 along)
{
    int2 other = cell + along;
    if (!grid.contains(other))
        return 0.0;
    int a = grid.index(cell);
    int b = grid.index(other);
    float sill = max(bed[a], bed[b]);
    float levelA = max(water[a].x + bed[a], sill);
    float levelB = max(water[b].x + bed[b], sill);
    float depth = max(levelA, levelB) - sill;
    if (depth < MIN_FLOW_DEPTH)
        return 0.0;

    // What crosses the four sides of the box around the edge brings the speed of the neighbour it comes from.
    int2 across = along.yx;
    float here = grid.flux(cell, along);
    float before = max(0.5 * (grid.flux(cell - along, along) + here), 0.0);
    float after = max(-0.5 * (here + grid.flux(other, along)), 0.0);
    float left = max(0.5 * (grid.flux(cell - across, across) + grid.flux(other - across, across)), 0.0);
    float right = max(-0.5 * (grid.flux(cell, across) + grid.flux(other, across)), 0.0);
    float perFlux = push.step / (push.cellSize * max(0.5 * (water[a].x + water[b].x), MIN_FLOW_DEPTH));
    float carried = before * speedAt(grid, cell - along, along) + after * speedAt(grid, other, along)
        + left * speedAt(grid, cell - across, along) + right * speedAt(grid, cell + across, along);

    float speed = speedAt(grid, cell, along);
    float sideways = 0.25 * (speedAt(grid, cell, across) + speedAt(grid, other, across)
        + speedAt(grid, cell - across, across) + speedAt(grid, other - across, across));
    float friction = push.step * GRAVITY * push.manning * push.manning * length(float2(speed, sideways)) / pow(depth, 4.0 / 3.0);

    float pushed = push.step * GRAVITY * (levelA - levelB) / push.cellSize;
    float result = (speed + perFlux * carried + pushed) / (1.0 + perFlux * (before + after + left + right) + friction);

    // Never more than half a cell a step.
    float limit = 0.5 * push.cellSize / push.step;
    return clamp(result, -limit, limit);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    WaterGrid grid = { water, bed, push.cells };
    if (!grid.contains(cell))
        return;
    next[grid.index(cell)] = float4(water[grid.index(cell)].x, flow(grid, cell, int2(1, 0)), flow(grid, cell, int2(0, 1)), water[grid.index(cell)].w);
}
