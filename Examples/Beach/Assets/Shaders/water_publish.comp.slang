import shallow_water;
// What the sea's shader draws: the height of the surface (x), the depth (y) and the slope along x and z (zw); and what floats
// on it: foam (x) and the flow along x and z in m/s (yz), with how wet the sand is (w).
// The water ends somewhere in a cell, not at its edge: where some of the cells around are dry, the surface of the wet ones is drawn on over
// them, evened out. The depth is then that surface above the sand, below 0 where the sand is higher, and the shoreline is where it crosses 0.

static const float MIN_DRAWN_DEPTH = 0.002;
static const float DRY_DEPTH = -0.05; // where there is no water around
static const int REACH = 3;           // cells

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
RWStructuredBuffer<float> wetness; // 1 under water, then falls to 0 as the sand dries
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> drift;

/// The height of the surface around `cell` (x) and the share of the cells there that are wet (y).
float2 evenedOut(WaterGrid grid, int2 cell)
{
    float sum = 0.0;
    float total = 0.0;
    float all = 0.0;
    for (int z = -REACH; z <= REACH; z++)
        for (int x = -REACH; x <= REACH; x++)
        {
            int2 other = cell + int2(x, z);
            if (!grid.contains(other))
                continue;
            float weight = exp(-0.3 * (x * x + z * z));
            all += weight;
            int at = grid.index(other);
            if (water[at].x < MIN_DRAWN_DEPTH)
                continue;
            sum += weight * (water[at].x + bed[at]);
            total += weight;
        }

    return total > 0.0 ? float2(sum / total, total / all) : float2(bed[grid.index(cell)] + DRY_DEPTH, 0.0);
}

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
    float height = water[at].x + bed[at];
    float2 around = evenedOut(grid, cell);
    // Away from the shoreline the water is drawn as it is.
    height = lerp(around.x, height, water[at].x < MIN_DRAWN_DEPTH ? 0.0 : smoothstep(0.75, 1.0, around.y));
    float depth = max(height - bed[at], DRY_DEPTH);

    // On steep rock the evened-out surface can miss water that is there.
    float reached = max(smoothstep(-0.012, 0.004, depth), smoothstep(0.004, 0.01, water[at].x));
    float wet = max(wetness[at] - push.elapsed / push.dryTime, reached);
    wetness[at] = wet;

    float slopeX = heightOr(grid, cell + int2(1, 0), height) - heightOr(grid, cell - int2(1, 0), height);
    float slopeZ = heightOr(grid, cell + int2(0, 1), height) - heightOr(grid, cell - int2(0, 1), height);
    surface[id.xy] = float4(height, depth, float2(slopeX, slopeZ) / (2.0 * push.cellSize));
    float2 before = float2(cell.x > 0 ? water[at - 1].y : 0.0, cell.y > 0 ? water[at - push.cells].z : 0.0);
    drift[id.xy] = float4(water[at].w, 0.5 * (water[at].yz + before), wet);
}
