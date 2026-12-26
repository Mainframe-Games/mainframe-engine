import shallow_water;
// What the sea's shader draws: the height of the surface (x), the depth (y) and the slope along x and z (zw); and what floats
// on it: foam (x) and the flow along x and z in m/s (yz). Where there is
// no water the surface goes on from the water beside it, but under the sand, so the shoreline falls between the cells.

static const float MIN_DRAWN_DEPTH = 0.002;
static const float UNDER_SAND = 0.02;

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> drift;

/// The height of the surface in `cell`; `other` where there is none or it is outside.
float heightOr(WaterGrid grid, int2 cell, float other)
{
    if (!grid.contains(cell))
        return other;
    int at = grid.index(cell);
    return water[at].x < MIN_DRAWN_DEPTH ? other : water[at].x + bed[at];
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    WaterGrid grid = { water, bed, push.cells };
    if (!grid.contains(cell))
        return;
    int at = grid.index(cell);
    float depth = water[at].x;
    float height = depth + bed[at];
    if (depth < MIN_DRAWN_DEPTH)
    {
        float sand = bed[at] - UNDER_SAND;
        float lowest = min(min(heightOr(grid, cell + int2(1, 0), sand), heightOr(grid, cell - int2(1, 0), sand)),
            min(heightOr(grid, cell + int2(0, 1), sand), heightOr(grid, cell - int2(0, 1), sand)));
        surface[id.xy] = float4(min(lowest, sand), 0.0, 0.0, 0.0);
        drift[id.xy] = 0.0;
        return;
    }

    float slopeX = heightOr(grid, cell + int2(1, 0), height) - heightOr(grid, cell - int2(1, 0), height);
    float slopeZ = heightOr(grid, cell + int2(0, 1), height) - heightOr(grid, cell - int2(0, 1), height);
    surface[id.xy] = float4(height, depth, float2(slopeX, slopeZ) / (2.0 * push.cellSize));
    float2 before = float2(cell.x > 0 ? water[at - 1].y : 0.0, cell.y > 0 ? water[at - push.cells].z : 0.0);
    drift[id.xy] = float4(water[at].w, 0.5 * (water[at].yz + before), 0.0);
}
