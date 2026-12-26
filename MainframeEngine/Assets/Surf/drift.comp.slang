import mainframe.shallow_water;
// What the sea's shader and the ground's draw besides the surface: foam (x), the flow along x and z in m/s (yz), and how wet the ground is (w).
// Where a wave turned back it leaves the corners of the cells and of its tongues. Sand draws water, so the edge is drawn where half of the
// ground around is wet: round and as sharp as before, and it dries evenly.

static const float SPACING = 0.25; // metres between the places looked at
static const int REACH = 5;        // of them, to each side

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> wetness;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> drift;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    if (any(cell >= push.cells))
        return;
    int at = cell.y * push.cells + cell.x;
    float reached = 0.0; // the weight of the wet places
    float wet = 0.0;
    float all = 0.0;
    for (int z = -REACH; z <= REACH; z++)
        for (int x = -REACH; x <= REACH; x++)
        {
            int away = x * x + z * z;
            int2 other = cell + int2(round(float2(x, z) * SPACING / push.cellSize));
            if (away > REACH * REACH || any(other < 0) || any(other >= push.cells))
                continue;
            float weight = exp(-0.16 * away);
            float there = wetness[other.y * push.cells + other.x];
            all += weight;
            reached += there > 0.0 ? weight : 0.0;
            wet += weight * there;
        }

    float share = smoothstep(0.25, 0.6, reached / all);
    float2 before = float2(cell.x > 0 ? water[at - 1].y : 0.0, cell.y > 0 ? water[at - push.cells].z : 0.0);
    drift[id.xy] = float4(water[at].w, 0.5 * (water[at].yz + before), reached > 0.0 ? share * wet / reached : 0.0);
}
