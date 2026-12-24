// The GPU scene's second pass (docs/rendering/gpu-scene.md): gives every bucket its places in the view's instances, as many as
// were counted, and writes its indirect draws. Which bucket comes first does not matter, so one counter is enough.

#include "gpu_scene.slang"

[[vk::binding(0, 0)]] StructuredBuffer<CullBucket> buckets;
[[vk::binding(1, 0)]] StructuredBuffer<CullDraw> draws;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> counts; // in: how many; out: the next free place. Then one: the places given away
[[vk::binding(3, 0)]] RWStructuredBuffer<uint> args;   // per draw: VkDrawIndexedIndirectCommand

struct Push
{
    uint buckets;
    uint pad0, pad1, pad2;
};
[[vk::push_constant]] ConstantBuffer<Push> push;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint bucket = id.x;
    if (bucket >= push.buckets)
        return;
    uint count = counts[bucket];
    uint first = 0;
    if (count > 0)
        InterlockedAdd(counts[push.buckets], count, first);
    counts[bucket] = first;

    CullBucket b = buckets[bucket];
    for (uint d = b.firstDraw; d < b.firstDraw + b.draws; d++)
    {
        args[d * 5 + 0] = draws[d].indexCount;
        args[d * 5 + 1] = count;
        args[d * 5 + 2] = draws[d].firstIndex;
        args[d * 5 + 3] = asuint(draws[d].vertexOffset);
        args[d * 5 + 4] = first;
    }
}
