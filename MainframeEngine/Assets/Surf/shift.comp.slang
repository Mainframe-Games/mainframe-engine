import mainframe.shallow_water;
import mainframe.sea_waves;
// The first half of a move of the patch: each cell takes over the water of the cell that was at its place in the world. Cells that come in anew
// begin with the waves of the ocean. The bed is the new one already.

struct ShiftPush
{
    int cells;
    float cellSize;
    int2 moved;    // cells along x and z
    int waveCount;
    int pad;
};

[[vk::push_constant]] ConstantBuffer<ShiftPush> push;
StructuredBuffer<float4> water;
StructuredBuffer<float> bed;
StructuredBuffer<float> wetness;
StructuredBuffer<float4> waves; // of the ocean (seaWave), around the new middle
RWStructuredBuffer<float4> next;
RWStructuredBuffer<float> nextWetness;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 cell = int2(id.xy);
    if (any(cell >= push.cells))
        return;
    int at = cell.y * push.cells + cell.x;
    int2 before = cell + push.moved;
    if (all(before >= 0) && all(before < push.cells))
    {
        int from = before.y * push.cells + before.x;
        next[at] = water[from];
        nextWetness[at] = wetness[from];
        return;
    }

    float2 place = (float2(cell) + 0.5) * push.cellSize - 0.5 * push.cells * push.cellSize;
    next[at] = float4(seaColumn(waves, 0, push.waveCount, place, bed[at], push.cellSize), 0.0);
    nextWetness[at] = 0.0;
}
