// GPU instance source render tests (docs/shaders/compute.md#gpu-instance-sources): appends every instance i of `all` with
// i % 3 == 1 (3 of 10) to `visible`, moved by `offset` along X, and the same instance moved by `previousOffset` to
// `previous` at the same slot. counts[0] is the append counter. Instances are MeshInstanceData: 21 words, the
// translation's X at word 12.
struct Push
{
    uint count;
    float offset;
    float previousOffset;
    uint pad;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
StructuredBuffer<uint> all;
RWStructuredBuffer<uint> visible;
RWStructuredBuffer<uint> previous;
RWStructuredBuffer<uint> counts;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= push.count || i % 3 != 1)
        return;
    uint slot;
    InterlockedAdd(counts[0], 1u, slot);
    for (uint w = 0; w < 21; w++)
    {
        uint v = all[i * 21 + w];
        visible[slot * 21 + w] = v;
        previous[slot * 21 + w] = v;
    }

    float x = asfloat(all[i * 21 + 12]);
    visible[slot * 21 + 12] = asuint(x + push.offset);
    previous[slot * 21 + 12] = asuint(x + push.previousOffset);
}
