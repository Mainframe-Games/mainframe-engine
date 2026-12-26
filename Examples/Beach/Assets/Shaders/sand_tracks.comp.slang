import mainframe.shallow_water;
import floating;
import sand;
// The tracks: bodies press dents with a rim, dry sand slides back into them, and waves wash them out. Runs once a frame, from `tracks` to
// `next`; the next frame has the two the other way round.

[[vk::push_constant]] ConstantBuffer<SandPush> push;
StructuredBuffer<FloatingBody> bodies;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
StructuredBuffer<float> wetness;
StructuredBuffer<float> tracks;
RWStructuredBuffer<float> next;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> relief; // the height of the tracks and their slope along x and z

float trackAt(int2 cell)
{
    cell = clamp(cell, 0, push.tracks - 1);
    return tracks[cell.y * push.tracks + cell.x];
}

/// The height of the bed at a place, between the middles of four cells.
float bedAt(float2 place)
{
    float2 spot = clamp(place / push.cellSize + 0.5 * push.cells - 0.5, 0.0, push.cells - 1.001);
    int2 cell = int2(spot);
    float2 part = frac(spot);
    int at = cell.y * push.cells + cell.x;
    return lerp(lerp(bed[at], bed[at + 1], part.x), lerp(bed[at + push.cells], bed[at + push.cells + 1], part.x), part.y);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    if (any(cell >= push.tracks))
        return;
    float2 place = push.tracksCorner + (float2(cell) + 0.5) * push.trackSize;
    int2 below = clamp(int2(floor(place / push.cellSize + 0.5 * push.cells)), 0, push.cells - 1);
    int at = below.y * push.cells + below.x;
    float4 column = water[at];
    float height = trackAt(cell);

    // Damp sand holds a steep side, dry sand does not.
    float steepest = lerp(0.6, 1.6, smoothstep(0.1, 0.5, wetness[at]));
    height -= slide(height, trackAt(cell + int2(1, 0)), push.trackSize, steepest) + slide(height, trackAt(cell - int2(1, 0)), push.trackSize, steepest)
        + slide(height, trackAt(cell + int2(0, 1)), push.trackSize, steepest) + slide(height, trackAt(cell - int2(0, 1)), push.trackSize, steepest);

    float ground = 0.0;
    bool known = false;
    for (int i = 0; i < push.pressers; i++)
    {
        FloatingBody body = bodies[i];
        const float RIM = 0.06;
        float2 along = body.to.xz - body.from.xz;
        float t = saturate(dot(place - body.from.xz, along) / max(dot(along, along), 1e-6));
        float3 middle = lerp(body.from, body.to, t);
        float away = distance(place, middle.xz);
        if (away >= body.radius + RIM)
            continue;
        if (!known)
            ground = bedAt(place);
        known = true;
        middle.y += body.onSand * ground;
        float deepest = middle.y - body.radius - ground; // below 0 where it is in the sand
        if (away < body.radius)
        {
            float under = middle.y - sqrt(body.radius * body.radius - away * away) - ground;
            height = min(height, max(under, -0.12));
        }

        // What is pressed out stands up around it. The body is as wide as its section at the height of the sand.
        if (deepest < -0.004)
        {
            float wide = sqrt(max(body.radius * body.radius - (middle.y - ground) * (middle.y - ground), 0.0));
            float past = (away - wide) / RIM;
            if (past > 0.0 && past < 1.0)
                height = max(height, 0.4 * min(-deepest, 0.05) * sin(3.14159 * sqrt(past)));
        }
    }

    // A wave takes them, the faster the sooner.
    if (column.x > 0.004)
        height *= exp(-push.elapsed * (0.5 + 3.0 * length(column.yz)) * smoothstep(0.004, 0.03, column.x));
    next[cell.y * push.tracks + cell.x] = height;

    float2 slope = float2(trackAt(cell + int2(1, 0)) - trackAt(cell - int2(1, 0)), trackAt(cell + int2(0, 1)) - trackAt(cell - int2(0, 1))) / (2.0 * push.trackSize);
    relief[id.xy] = float4(height, slope, 0.0);
}
