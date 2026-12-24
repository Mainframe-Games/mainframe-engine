// The GPU scene's first pass (docs/rendering/gpu-scene.md): tests every instance of the chunks the CPU listed against their
// view or shadow pass, notes the error a level of detail may have there (kUnseen: not drawn) and counts it into the buckets it draws in.
// The tests are RenderCulling's: GeometryInstance3D.IsInVisibilityRange, Frustum.Intersects, LodSelection.AllowedError.

#include "gpu_scene.slang"

[[vk::binding(0, 0)]] StructuredBuffer<CullView> views;
[[vk::binding(1, 0)]] StructuredBuffer<CullGroup> groups;
[[vk::binding(2, 0)]] StructuredBuffer<CullSet> sets;
[[vk::binding(3, 0)]] StructuredBuffer<CullBucket> buckets;
[[vk::binding(4, 0)]] StructuredBuffer<SceneBounds> bounds;
[[vk::binding(5, 0)]] RWStructuredBuffer<float> seen;
[[vk::binding(6, 0)]] RWStructuredBuffer<uint> counts; // per bucket: how many
[[vk::binding(7, 0)]] RWStructuredBuffer<uint> nearest; // per set, of the view with texture requests: two distances (GpuSetDistance)
[[vk::binding(8, 0)]] StructuredBuffer<SceneDetail> details;

struct Push
{
    uint groups;
    uint pad0, pad1, pad2;
};
[[vk::push_constant]] ConstantBuffer<Push> push;

static const float kUnseen = -1.0;

// RenderInstanceFlags: Visible and Ready, and none of PerFrame, AsksRange, Fades and FacesCamera, which the CPU draws.
static const uint kDrawn = 1 | 2;
static const uint kCasts = 8;
static const uint kHasRange = 32;
static const uint kOnCpu = 4 | 64 | 128 | 256;

// MeshRenderer.CasterPasses: a Fine caster is not in the coarse passes, a Coarse one is from any distance.
bool isCasting(uint flags, bool inRange, uint passes)
{
    uint lod = flags >> 16;
    if (passes == 1) // fine
        return inRange;
    return lod == 2 || (lod == 0 && inRange);
}

bool isInRange(uint v, SceneBounds b, SceneDetail detail)
{
    float distance = length(views[v].camera - (b.lower + b.upper) * 0.5);
    return !(detail.begin > 0.0 && distance < detail.begin) && !(detail.end > 0.0 && distance >= detail.end);
}

bool isLit(float4 light, float3 lower, float3 upper)
{
    float3 away = clamp(light.xyz, lower, upper) - light.xyz;
    return !(light.w > 0.0) || dot(away, away) <= light.w * light.w;
}

bool isInView(uint v, float3 lower, float3 upper)
{
    float3 center = (lower + upper) * 0.5;
    float3 extents = (upper - lower) * 0.5;
    for (uint p = 0; p < 6; p++)
    {
        float4 plane = views[v].planes[p];
        if (dot(plane.xyz, center) + plane.w + dot(abs(plane.xyz), extents) < 0.0)
            return false;
    }

    return true;
}

// MeshRenderer.RequestTextures: how near the set's instances are. Positive floats compare like their bits.
void noteDistance(uint v, SceneBounds b, SceneDetail detail)
{
    float near = views[v].requestNear;
    if (near < 0.0)
        return;
    float distance = length(views[v].camera - clamp(views[v].camera, b.lower, b.upper));
    distance = max(near, distance - views[v].requestLookahead);
    InterlockedMin(nearest[b.set * 2], asuint(distance));
    InterlockedMin(nearest[b.set * 2 + 1], asuint((views[v].perspective != 0 ? distance : 1.0) / detail.maxScale));
}

float allowedError(uint v, SceneBounds b, SceneDetail detail)
{
    float pixels = views[v].lodPixelScale * detail.maxScale;
    if (!(pixels > 0.0) || !(detail.lodBias > 0.0) || !(views[v].lodThreshold > 0.0))
        return 0.0;
    if (views[v].perspective != 0)
    {
        float distance = length(views[v].camera - clamp(views[v].camera, b.lower, b.upper));
        if (!(distance > 0.0))
            return 0.0;
        pixels /= distance;
    }

    return views[v].lodThreshold / detail.lodBias / pixels;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint index = group.y * kGroupsPerRow + group.x;
    if (index >= push.groups)
        return;
    CullGroup rows = groups[index];
    uint v = rows.view;
    uint item = index * kRows + thread;
    if (thread >= rows.rows)
    {
        seen[item] = kUnseen;
        return;
    }

    SceneBounds b = bounds[rows.firstRow + thread];
    uint passes = views[v].casterPasses;
    if ((b.flags & kDrawn) != kDrawn || (b.flags & kOnCpu) != 0 || !isInView(v, b.lower, b.upper)
        || (passes != 0 && ((b.flags & kCasts) == 0 || !isLit(views[v].light, b.lower, b.upper))))
    {
        seen[item] = kUnseen;
        return;
    }

    SceneDetail detail = details[rows.firstRow + thread];
    bool inRange = (b.flags & kHasRange) == 0 || isInRange(v, b, detail);
    CullSet set = sets[views[v].firstSet + b.set];
    if (set.lists == 0 || (passes == 0 ? !inRange : !isCasting(b.flags, inRange, passes)))
    {
        seen[item] = kUnseen;
        return;
    }

    float error = set.levels > 1 ? allowedError(v, b, detail) : 0.0;
    seen[item] = error;
    noteDistance(v, b, detail);
    for (uint i = 0; i < set.lists; i++)
    {
        uint first = set.firstBucket + i * set.levels;
        InterlockedAdd(counts[first + selectLevel(buckets, first, set.levels, error)], 1);
    }
}
