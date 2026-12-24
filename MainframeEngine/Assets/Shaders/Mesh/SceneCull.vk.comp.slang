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
static const uint kOnCpu = 4 | 64 | 128 | 256;

// MeshRenderer.CasterPasses: a Fine caster is not in the coarse passes, a Coarse one is from any distance.
bool isCasting(uint flags, bool inRange, uint passes)
{
    uint lod = flags >> 16;
    if (passes == 1) // fine
        return inRange;
    return lod == 2 || (lod == 0 && inRange);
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

float allowedError(uint v, SceneBounds b)
{
    float pixels = views[v].lodPixelScale * b.maxScale;
    if (!(pixels > 0.0) || !(b.lodBias > 0.0) || !(views[v].lodThreshold > 0.0))
        return 0.0;
    if (views[v].perspective != 0)
    {
        float distance = length(views[v].camera - clamp(views[v].camera, b.lower, b.upper));
        if (!(distance > 0.0))
            return 0.0;
        pixels /= distance;
    }

    return views[v].lodThreshold / b.lodBias / pixels;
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
    CullSet set = sets[views[v].firstSet + b.set];
    float distance = length(views[v].camera - (b.lower + b.upper) * 0.5);
    bool inRange = !(b.begin > 0.0 && distance < b.begin) && !(b.end > 0.0 && distance >= b.end);
    uint passes = views[v].casterPasses;
    if ((b.flags & kDrawn) != kDrawn || (b.flags & kOnCpu) != 0 || set.draws == 0
        || (passes == 0 ? !inRange : (b.flags & kCasts) == 0 || !isCasting(b.flags, inRange, passes) || !isLit(views[v].light, b.lower, b.upper))
        || !isInView(v, b.lower, b.upper))
    {
        seen[item] = kUnseen;
        return;
    }

    float error = set.levels > 1 ? allowedError(v, b) : 0.0;
    seen[item] = error;
    for (uint d = 0; d < set.draws; d++)
    {
        uint first = set.firstBucket + d * set.levels;
        InterlockedAdd(counts[first + selectLevel(buckets, first, set.levels, error)], 1);
    }
}
