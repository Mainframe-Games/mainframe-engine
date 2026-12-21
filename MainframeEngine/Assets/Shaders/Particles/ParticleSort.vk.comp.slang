// GPU particle sort (ADR 0303, docs/rendering/particles-3d.md#sorting): a bitonic sort of one emitter's (key, slot) pairs,
// ascending by key, over a power-of-two count of at least 1,024. Shared memory only, no subgroup operations: groups of
// 128 threads hold blocks of 1,024 pairs (8 KB, inside Vulkan's guaranteed 16 KB and 128 invocations). The simulator
// records the passes ParticleSimulator.SortPass lists:
//
// - mode 0: each block sorts itself (merge sizes 2 to 1,024), alternating direction by block for the merges above;
// - mode 1: one compare-exchange per thread across the whole buffer, for merge size `k` and stride `j` ≥ 1,024;
// - mode 2: each block finishes merge size `k` for the strides below 1,024.

struct SortPush
{
    uint count;
    uint k;
    uint j;
    uint mode;
};

[[vk::push_constant]] ConstantBuffer<SortPush> sortRun;
[[vk::binding(0, 0)]] RWStructuredBuffer<uint2> keys;

static const uint kBlock = 1024u;
static const uint kThreads = 128u;

groupshared uint2 block[kBlock];

// The pair of compare-exchange `t` for stride `j`: the lower index has bit `j` clear.
uint pairLow(uint t, uint j)
{
    uint low = t & (j - 1u);
    return ((t - low) << 1u) + low;
}

void order(inout uint2 a, inout uint2 b, bool ascending)
{
    if (ascending ? a.x > b.x : a.x < b.x)
    {
        uint2 swap = a;
        a = b;
        b = swap;
    }
}

// Merge size `k`, strides `from` down to 1, inside the block starting at `base`.
void sortBlock(uint t, uint base, uint k, uint from)
{
    for (uint j = from; j > 0u; j >>= 1u)
    {
        for (uint q = 0u; q < kBlock / 2u / kThreads; q++)
        {
            uint a = pairLow(t + q * kThreads, j);
            uint2 x = block[a];
            uint2 y = block[a + j];
            order(x, y, ((base + a) & k) == 0u);
            block[a] = x;
            block[a + j] = y;
        }

        GroupMemoryBarrierWithGroupSync();
    }
}

[shader("compute")]
[numthreads(128, 1, 1)]
void main(uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID, uint3 id : SV_DispatchThreadID)
{
    if (sortRun.mode == 1u)
    {
        uint a = pairLow(id.x, sortRun.j);
        if (a + sortRun.j >= sortRun.count)
            return;
        uint2 x = keys[a];
        uint2 y = keys[a + sortRun.j];
        order(x, y, (a & sortRun.k) == 0u);
        keys[a] = x;
        keys[a + sortRun.j] = y;
        return;
    }

    uint t = local.x;
    uint base = group.x * kBlock;
    for (uint q = 0u; q < kBlock / kThreads; q++)
        block[t + q * kThreads] = keys[base + t + q * kThreads];
    GroupMemoryBarrierWithGroupSync();

    if (sortRun.mode == 0u)
    {
        for (uint k = 2u; k <= kBlock; k <<= 1u)
            sortBlock(t, base, k, k >> 1u);
    }
    else
        sortBlock(t, base, sortRun.k, kBlock / 2u);

    for (uint q = 0u; q < kBlock / kThreads; q++)
        keys[base + t + q * kThreads] = block[t + q * kThreads];
}
