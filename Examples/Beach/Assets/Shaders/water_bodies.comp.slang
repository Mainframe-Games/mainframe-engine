import shallow_water;
import floating;
// What floating bodies do to the water, once a frame before its steps: they press it aside and drag it along. A column rises by as much
// as the body in it takes up, and falls again when the body leaves, so no water is made or lost
// (after Chentanez and Müller, "Real-time simulation of large bodies of water with small scale details", 2010).

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
StructuredBuffer<FloatingBody> bodies;
StructuredBuffer<float> bed;
RWStructuredBuffer<float4> water;
RWStructuredBuffer<float> pressed; // metres of each column that bodies took up in the last frame

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    const float DRAG = 5.0; // a second
    int2 cell = int2(id.xy);
    if (any(cell >= push.cells))
        return;
    int at = cell.y * push.cells + cell.x;
    float4 column = water[at];
    float2 place = (float2(cell) + 0.5) * push.cellSize - 0.5 * push.cells * push.cellSize;
    float level = bed[at] + column.x;
    float taken = 0.0;
    for (int i = 0; i < push.bodies; i++)
    {
        FloatingBody body = bodies[i];
        // Never narrower than the cells can hold: a wider and flatter body of the same volume moves over them without a jolt.
        float reach = body.radius + 2.0 * push.cellSize;
        float2 along = body.to.xz - body.from.xz;
        float t = saturate(dot(place - body.from.xz, along) / max(dot(along, along), 1e-6));
        float3 middle = lerp(body.from, body.to, t);
        float2 away = place - middle.xz;
        float room = reach * reach - dot(away, away);
        if (room <= 0.0)
            continue;
        float half = sqrt(room) * body.radius * body.radius / (reach * reach);
        float under = max(min(level, middle.y + half) - max(middle.y - half, bed[at]), 0.0);
        if (under <= 0.0)
            continue;
        taken += under;
        float follow = (1.0 - exp(-push.elapsed * DRAG)) * under / max(column.x, under);
        column.yz = lerp(column.yz, body.speedAt(middle).xz, follow);
    }

    if (taken == 0.0 && abs(pressed[at]) < 1e-6)
        return;
    // Not at once, or a body that moves on leaves a hole. And as much as there is: what a column could not give away stays noted for the next frame.
    const float YIELD = 6.0; // a second
    float rise = max((taken - pressed[at]) * (1.0 - exp(-push.elapsed * YIELD)), -column.x);
    column.x += rise;
    pressed[at] += rise;
    water[at] = column;
}
