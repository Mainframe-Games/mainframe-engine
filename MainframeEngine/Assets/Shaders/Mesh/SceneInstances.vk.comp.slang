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

struct Push
{
    uint groups;
    uint pad0, pad1, pad2;
};
[[vk::push_constant]] ConstantBuffer<Push> push;

// MeshInstanceData. The matrix is in single floats because float4s would make the stride 96 instead of 84 bytes.
struct MeshInstance
{
    float m11, m12, m13, m14;
    float m21, m22, m23, m24;
    float m31, m32, m33, m34;
    float m41, m42, m43, m44;
    uint objectId;
    uint customXY, customZW;
    uint instanceIndex;
    uint decalMask;
};

[[vk::binding(9, 0)]] RWStructuredBuffer<MeshInstance> instances;
[[vk::binding(10, 0)]] RWStructuredBuffer<MeshInstance> previous; // the same places; only the matrix is read

// All of it, also what never changes: leaving those words out made the pass twice as slow on the M5.
MeshInstance placed(uint v, float4 m0, float4 m1, float4 m2, uint objectId, uint decals)
{
    float3 at = m2.yzw - views[v].origin;
    MeshInstance i;
    i.m11 = m0.x; i.m12 = m0.y; i.m13 = m0.z; i.m14 = 0.0;
    i.m21 = m0.w; i.m22 = m1.x; i.m23 = m1.y; i.m24 = 0.0;
    i.m31 = m1.z; i.m32 = m1.w; i.m33 = m2.x; i.m34 = 0.0;
    i.m41 = at.x; i.m42 = at.y; i.m43 = at.z; i.m44 = 1.0;
    i.objectId = objectId;
    i.customXY = 0; i.customZW = 0;
    i.instanceIndex = 0;
    i.decalMask = decals;
    return i;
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
    SceneModel m = models[row];
    CullSet set = sets[views[v].firstSet + m.set];
    uint mask = views[v].decals > 0 ? decalMask(v, bounds[row]) : 0;
    for (uint i = 0; i < set.lists; i++)
    {
        uint bucket = set.firstBucket + i * set.levels;
        uint decals = buckets[bucket].decals;
        bucket += selectLevel(buckets, bucket, set.levels, error);
        uint place;
        InterlockedAdd(next[bucket], 1, place);
        instances[place] = placed(v, m.m0, m.m1, m.m2, m.objectId, decals != 0 ? mask : 0);
        if (views[v].writesPrevious == 0)
            continue;
        if (m.movedFrame == views[v].frame)
            previous[place] = placed(v, movedWords(m.previous), movedWords(m.previous + 4), movedWords(m.previous + 8), 0, 0);
        else
            previous[place] = placed(v, m.m0, m.m1, m.m2, 0, 0);
    }
}
