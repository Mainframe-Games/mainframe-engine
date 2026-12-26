// What bodies in the water do to it, once a frame before its steps: they press it aside, drag it along and beat it to foam. A column rises by as
// much as the body in it takes up, and falls again when the body leaves, so no water is made or lost
// (after Chentanez and Müller, "Real-time simulation of large bodies of water with small scale details", 2010).

struct PressPush
{
    int cells;      // along each side
    float cellSize; // metres
    float elapsed;  // seconds of the frame's steps
    int bodies;
    int moved;      // 1 if the cells cover other ground than in the last frame
};

struct Body
{
    float3 from; // of a log; the same as `to` for a ball
    float radius;
    float3 to;
    float pad0;
    float3 speed; // m/s, of its middle
    float pad1;
    float3 spin;  // rad/s
    float pad2;

    float3 speedAt(float3 place) { return speed + cross(spin, place - 0.5 * (from + to)); }
};

[[vk::push_constant]] ConstantBuffer<PressPush> push;
StructuredBuffer<Body> bodies;
StructuredBuffer<float> bed;
RWStructuredBuffer<float4> water;
RWStructuredBuffer<float> pressed; // metres of each column that bodies took up in the last frame

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    const float DRAG = 5.0;  // a second
    const float YIELD = 6.0; // a second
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
        Body body = bodies[i];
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
        float3 speed = body.speedAt(middle);
        float follow = (1.0 - exp(-push.elapsed * DRAG)) * under / max(column.x, under);
        float past = length(speed - float3(column.y, 0.0, column.z));
        column.yz = lerp(column.yz, speed.xz, follow);
        column.w = saturate(column.w + push.elapsed * 4.0 * smoothstep(1.0, 5.0, past));
    }

    if (push.moved != 0)
    {
        pressed[at] = taken; // what is there gave way at its old place
        return;
    }

    if (taken == 0.0 && abs(pressed[at]) < 1e-6)
        return;
    // Not at once, or a body that moves on leaves a hole. And as much as there is: what a column could not give away stays noted for the next frame.
    float rise = max((taken - pressed[at]) * (1.0 - exp(-push.elapsed * YIELD)), -column.x);
    column.x += rise;
    pressed[at] += rise;
    water[at] = column;
}
