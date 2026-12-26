import mainframe.shallow_water;
import sand;
// The bed: water carries sand along by the formula of Meyer-Peter and Müller, and what is too steep slides. What leaves one cell over an
// edge enters the other, so no sand is made or lost. Runs twice a frame, from `bed` to `next` and back.

[[vk::push_constant]] ConstantBuffer<SandPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
StructuredBuffer<float2> ground;  // the bed at the start (x), and rock or sand too deep to move (y)
RWStructuredBuffer<float> next;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> shape; // how much higher the bed is than at the start, and the slope of that along x and z

int indexOf(int2 cell) { return cell.y * push.cells + cell.x; }

bool contains(int2 cell) { return all(cell >= 0) && all(cell < push.cells); }

/// Metres of height that go from `cell` to `cell + along` in this pass.
float crossing(int2 cell, int2 along)
{
    int2 other = cell + along;
    if (!contains(cell) || !contains(other))
        return 0.0;
    int a = indexOf(cell);
    int b = indexOf(other);
    float half = 0.5 * push.elapsed;

    float depth = 0.5 * (water[a].x + water[b].x);
    float moved = 0.0;
    if (depth > 0.01)
    {
        const float GRAIN = 0.0004;     // metres
        const float LIGHTER = 1.65;     // the weight of a grain in water, in that of the water
        const float MANNING = 0.02;
        const float STILL = 0.047;      // the drag below which no grain moves
        float speed = along.x != 0 ? water[a].y : water[a].z;
        float drag = min(MANNING * MANNING * speed * speed / (pow(depth, 1.0 / 3.0) * LIGHTER * GRAIN), 3.0);
        float load = 8.0 * pow(max(drag - STILL, 0.0), 1.5) * sqrt(LIGHTER * GRAVITY * GRAIN * GRAIN * GRAIN);
        // The beach starts in the shape its waves keep it in: from where sand has gathered more goes away than comes.
        const float BACK = 12.0;
        float gathered = ((bed[b] - ground[b].x) - (bed[a] - ground[a].x)) / push.cellSize;
        moved = load * (sign(speed) - BACK * gathered) * push.transport * half / push.cellSize;
        moved = clamp(moved, -0.002, 0.002);
    }

    float steepest = depth > 0.01 ? 0.55 : 0.75;
    moved += slide(bed[a], bed[b], push.cellSize, steepest);
    // Out of a cell only what lies on the rock, a quarter of it at most.
    float loose = moved > 0.0 ? bed[a] - ground[a].y : bed[b] - ground[b].y;
    float quarter = 0.24 * max(loose, 0.0);
    moved = clamp(moved, -quarter, quarter);
    float edge = (min(cell.x, other.x) + 0.5) * push.cellSize - push.seaBand;
    return moved * saturate(edge / 4.0);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    if (!contains(cell))
        return;
    int at = indexOf(cell);
    const int2 x = int2(1, 0);
    const int2 z = int2(0, 1);
    next[at] = bed[at] + crossing(cell - x, x) - crossing(cell, x) + crossing(cell - z, z) - crossing(cell, z);

    int4 around = int4(indexOf(max(cell - x, 0)), indexOf(min(cell + x, push.cells - 1)), indexOf(max(cell - z, 0)), indexOf(min(cell + z, push.cells - 1)));
    float4 higher = float4(bed[around.x] - ground[around.x].x, bed[around.y] - ground[around.y].x, bed[around.z] - ground[around.z].x, bed[around.w] - ground[around.w].x);
    shape[id.xy] = float4(next[at] - ground[at].x, float2(higher.y - higher.x, higher.w - higher.z) / (2.0 * push.cellSize), 0.0);
}
