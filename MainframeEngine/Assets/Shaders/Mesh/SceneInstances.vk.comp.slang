// The GPU scene's third pass (docs/rendering/gpu-scene.md): writes the instances the first one saw to their buckets' places, as
// MeshInstanceData relative to the render origin, and last frame's matrices beside them for the depth prepass. The order
// within a bucket is any.

#include "gpu_scene.slang"

[[vk::binding(0, 0)]] StructuredBuffer<CullView> views;
[[vk::binding(1, 0)]] StructuredBuffer<CullGroup> groups;
[[vk::binding(2, 0)]] StructuredBuffer<CullSet> sets;
[[vk::binding(3, 0)]] StructuredBuffer<CullBucket> buckets;
[[vk::binding(4, 0)]] StructuredBuffer<SceneBounds> bounds;
[[vk::binding(5, 0)]] StructuredBuffer<SceneModel> models;
[[vk::binding(6, 0)]] StructuredBuffer<uint> moved; // the matrices before this frame's moves, 12 words each
[[vk::binding(7, 0)]] StructuredBuffer<float> seen;
[[vk::binding(8, 0)]] RWStructuredBuffer<uint> next;
[[vk::binding(9, 0)]] RWStructuredBuffer<uint> instances; // MeshInstanceData: 21 words
[[vk::binding(10, 0)]] RWStructuredBuffer<uint> previous; // the same places; only the matrix is read

struct Push
{
    uint groups;
    uint pad0, pad1, pad2;
};
[[vk::push_constant]] ConstantBuffer<Push> push;

static const uint kWords = 21;

void writeModel(uint v, RWStructuredBuffer<uint> target, uint word, float4 m0, float4 m1, float4 m2)
{
    float3 origin = views[v].origin;
    target[word + 0] = asuint(m0.x);
    target[word + 1] = asuint(m0.y);
    target[word + 2] = asuint(m0.z);
    target[word + 3] = 0;
    target[word + 4] = asuint(m0.w);
    target[word + 5] = asuint(m1.x);
    target[word + 6] = asuint(m1.y);
    target[word + 7] = 0;
    target[word + 8] = asuint(m1.z);
    target[word + 9] = asuint(m1.w);
    target[word + 10] = asuint(m2.x);
    target[word + 11] = 0;
    target[word + 12] = asuint(m2.y - origin.x);
    target[word + 13] = asuint(m2.z - origin.y);
    target[word + 14] = asuint(m2.w - origin.z);
    target[word + 15] = asuint(1.0);
}

float4 movedWords(uint word)
{
    return float4(asfloat(moved[word]), asfloat(moved[word + 1]), asfloat(moved[word + 2]), asfloat(moved[word + 3]));
}

// DecalSelection.MaskFor.
uint decalMask(uint v, SceneBounds b)
{
    uint mask = 0;
    for (uint k = 0; k < views[v].decals; k++)
        if (all(views[v].decalLower[k].xyz <= b.upper) && all(views[v].decalUpper[k].xyz >= b.lower))
            mask |= 1u << k;
    return mask;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint index = group.y * kGroupsPerRow + group.x;
    if (index >= push.groups)
        return;
    float error = seen[index * kRows + thread];
    if (error < 0.0)
        return;

    uint row = groups[index].firstRow + thread;
    uint v = groups[index].view;
    SceneBounds b = bounds[row];
    SceneModel m = models[row];
    CullSet set = sets[views[v].firstSet + b.set];
    uint mask = views[v].decals > 0 ? decalMask(v, b) : 0;
    for (uint d = 0; d < set.draws; d++)
    {
        uint bucket = set.firstBucket + d * set.levels;
        uint decals = buckets[bucket].decals;
        bucket += selectLevel(buckets, bucket, set.levels, error);
        uint place;
        InterlockedAdd(next[bucket], 1, place);
        uint word = place * kWords;
        writeModel(v, instances, word, m.m0, m.m1, m.m2);
        instances[word + 16] = m.objectId;
        instances[word + 17] = 0;
        instances[word + 18] = 0;
        instances[word + 19] = 0;
        instances[word + 20] = decals != 0 ? mask : 0;
        if (views[v].writesPrevious == 0)
            continue;
        if (m.movedFrame == views[v].frame)
            writeModel(v, previous, word, movedWords(m.previous), movedWords(m.previous + 4), movedWords(m.previous + 8));
        else
            writeModel(v, previous, word, m.m0, m.m1, m.m2);
    }
}
