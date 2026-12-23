// The instances a game's compute pass wrote (GpuInstanceSource, docs/shaders/compute.md#gpu-instance-sources), copied with
// their positions relative to the render origin (docs/rendering/render-origin.md). A game's kernel knows places in the world only.
// One thread per entry of the list; those past the count do nothing. An instance is MeshInstanceData: 21 words, of which
// 12 to 14 are the translation.

static const uint kWords = 21;
static const uint kGroupsPerRow = 32768; // MultiMeshGpu.RelativeRow: a dispatch has at most 65,535 groups along one axis

struct Push
{
    float4 origin; // xyz
    uint capacity;
    uint countIndex;
    uint2 pad;
};

[[vk::binding(0, 0)]] StructuredBuffer<uint> source;
[[vk::binding(1, 0)]] StructuredBuffer<uint> counts;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> relative;
[[vk::push_constant]] ConstantBuffer<Push> push;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint index = id.y * (kGroupsPerRow * 64) + id.x;
    if (index >= min(push.capacity, counts[push.countIndex]))
        return;
    uint first = index * kWords;
    for (uint w = 0; w < kWords; w++)
    {
        uint value = source[first + w];
        if (w >= 12 && w < 15)
            value = asuint(asfloat(value) - push.origin[w - 12]);
        relative[first + w] = value;
    }
}
