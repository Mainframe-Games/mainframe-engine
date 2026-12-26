// The tracks in the sand around the camera (SurfTracks in C#): bodies press dents with a rim, dry sand slides back into them, and waves wash them
// out. Once a frame, from `tracks` to `next`; the next frame has the two the other way round. Terrain/TerrainSplat.vk.frag.slang draws them.
//
// A cell of the world always has the same place in the buffers, its index modulo TRACK_CELLS, so nothing is copied when the square moves: the cells
// that come into it begin flat.

static const int TRACK_CELLS = 2048; // SurfTracks.Cells
static const float TRACK_SIZE = 1.0 / 64.0;

struct TracksPush
{
    int2 corner;       // the cell of the world at -x and -z of the square
    int2 before;       // the same in the last frame
    float2 waterFrom;  // the corner of the square in the axes of the simulated water, from its middle, in metres
    float2 waterAcross; // the x axis of the water in the world
    float elapsed;     // seconds since the last frame
    float waterCell;   // metres
    int waterCells;    // along each side; 0 where no water is simulated
    int bodies;
};

struct Presser
{
    float2 from;     // from the corner of the square, in metres
    float height;    // of the middle over the ground there
    float radius;
    float2 to;
    float heightTo;
    float pad;
};

[[vk::push_constant]] ConstantBuffer<TracksPush> push;
StructuredBuffer<Presser> bodies;
StructuredBuffer<float4> water;
StructuredBuffer<float> wetness;
StructuredBuffer<float> tracks;
RWStructuredBuffer<float> next;

int placeOf(int2 cell)
{
    cell &= TRACK_CELLS - 1;
    return cell.y * TRACK_CELLS + cell.x;
}

float trackAt(int2 cell)
{
    int2 was = cell - push.before;
    return any(was < 0) || any(was >= TRACK_CELLS) ? 0.0 : tracks[placeOf(cell)];
}

/// Height that slides from the higher of two cells to the lower in one pass, where it is steeper than `steepest` between them.
float slide(float higher, float lower, float steepest)
{
    float over = higher - lower;
    return 0.2 * sign(over) * max(abs(over) - steepest * TRACK_SIZE, 0.0);
}

/// Depth, speed and wetness at a place of the square, between the middles of four cells of the water.
float3 waterAt(float2 place)
{
    float2 across = push.waterAcross;
    float2 at = push.waterFrom + float2(dot(place, across), dot(place, float2(-across.y, across.x)));
    at = at / push.waterCell + 0.5 * push.waterCells - 0.5;
    if (push.waterCells == 0 || any(at < 0.0) || any(at >= push.waterCells - 1))
        return float3(0.0);
    int2 cell = int2(at);
    float2 f = at - cell;
    float3 sum = float3(0.0);
    for (int i = 0; i < 4; i++)
    {
        int2 corner = int2(i & 1, i >> 1);
        int index = (cell.y + corner.y) * push.waterCells + cell.x + corner.x;
        float4 column = water[index];
        float2 part = lerp(1.0 - f, f, float2(corner));
        sum += part.x * part.y * float3(column.x, length(column.yz), wetness[index]);
    }
    return sum;
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    const float RIM = 0.06;     // metres
    const float DEEPEST = 0.12; // metres that sand gives way
    int2 local = (int2(id.xy) - push.corner) & (TRACK_CELLS - 1);
    int2 cell = push.corner + local;
    float2 place = (float2(local) + 0.5) * TRACK_SIZE;
    float height = trackAt(cell);
    float right = trackAt(cell + int2(1, 0));
    float left = trackAt(cell - int2(1, 0));
    float down = trackAt(cell + int2(0, 1));
    float up = trackAt(cell - int2(0, 1));
    float3 wave = float3(0.0);
    if (height != 0.0 || any(float4(right, left, down, up) != 0.0))
    {
        wave = waterAt(place);
        // Damp sand holds a steep side, dry sand does not.
        float steepest = lerp(0.6, 1.6, smoothstep(0.1, 0.5, wave.z));
        height -= slide(height, right, steepest) + slide(height, left, steepest) + slide(height, down, steepest) + slide(height, up, steepest);
    }

    for (int i = 0; i < push.bodies; i++)
    {
        Presser body = bodies[i];
        float2 along = body.to - body.from;
        float t = saturate(dot(place - body.from, along) / max(dot(along, along), 1e-6));
        float away = distance(place, body.from + along * t);
        if (away >= body.radius + RIM)
            continue;
        float middle = lerp(body.height, body.heightTo, t);
        if (away < body.radius)
            height = min(height, max(middle - sqrt(body.radius * body.radius - away * away), -DEEPEST));

        // What is pressed out stands up around it. The body is as wide as its section at the height of the sand.
        float deep = body.radius - middle;
        if (deep > 0.004)
        {
            float wide = sqrt(max(body.radius * body.radius - middle * middle, 0.0));
            float past = (away - wide) / RIM;
            if (past > 0.0 && past < 1.0)
                height = max(height, 0.4 * min(deep, 0.05) * sin(3.14159 * sqrt(past)));
        }
    }

    // A wave takes them, the faster the sooner.
    if (wave.x > 0.004)
        height *= exp(-push.elapsed * (0.5 + 3.0 * wave.y) * smoothstep(0.004, 0.03, wave.x));
    if (abs(height) < 1e-5)
        height = 0.0;
    next[placeOf(cell)] = height;
}
