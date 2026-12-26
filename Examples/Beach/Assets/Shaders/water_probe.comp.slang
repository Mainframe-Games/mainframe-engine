import mainframe.shallow_water;
import floating;
// The water at the points of each floating body, for the forces on it (Floating.cs): the height of the surface, the depth and the flow along x and z.

[[vk::push_constant]] ConstantBuffer<FloatingPush> push;
StructuredBuffer<FloatingBody> bodies;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
RWStructuredBuffer<float4> probes;

[shader("compute")]
[numthreads(FLOATING_POINTS, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int which = int(id.x) / FLOATING_POINTS;
    if (which >= push.bodies)
        return;
    FloatingBody body = bodies[which];
    float3 place = lerp(body.from, body.to, (int(id.x) % FLOATING_POINTS + 0.5) / FLOATING_POINTS);
    float2 spot = place.xz / push.cellSize + 0.5 * push.cells - 0.5;
    int2 corner = int2(floor(spot));
    float2 part = spot - floor(spot);

    const float ROLLER = 0.8;

    // Between four cells, as far as they have water.
    float4 sum = 0.0;
    float total = 0.0;
    float share = 0.0;
    for (int i = 0; i < 4; i++)
    {
        int2 step = int2(i & 1, i >> 1);
        int2 cell = clamp(corner + step, 0, push.cells - 1);
        int at = cell.y * push.cells + cell.x;
        float weight = (step.x == 1 ? part.x : 1.0 - part.x) * (step.y == 1 ? part.y : 1.0 - part.y);
        total += weight * bed[at];
        float4 column = water[at];
        if (column.x < MIN_FLOW_DEPTH)
            continue;
        float2 before = float2(cell.x > 0 ? water[at - 1].y : 0.0, cell.y > 0 ? water[at - push.cells].z : 0.0);
        // Where a wave breaks its top runs ahead of the water below, whose mean speed the column has.
        sum += weight * float4(column.x + bed[at], column.x, 0.5 * (column.yz + before) * (1.0 + ROLLER * column.w));
        share += weight;
    }

    probes[id.x] = share > 0.0 ? float4(sum.x / share, sum.y, sum.zw / share) : float4(total, 0.0, 0.0, 0.0);
}
