// The second half of a move of the patch (shift.comp): what was written beside is put where the steps read it.

struct SettlePush
{
    int cells;
};

[[vk::push_constant]] ConstantBuffer<SettlePush> push;
StructuredBuffer<float4> moved;
StructuredBuffer<float> movedWetness;
RWStructuredBuffer<float4> water;
RWStructuredBuffer<float> wetness;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= uint(push.cells)))
        return;
    uint at = id.y * push.cells + id.x;
    water[at] = moved[at];
    wetness[at] = movedWetness[at];
}
