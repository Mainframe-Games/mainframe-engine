// The GPU scene's first pass (docs/rendering/gpu-scene.md): tests every instance of the chunks the CPU listed against the
// view, notes the error a level of detail may have there (kUnseen: not drawn) and counts it into the buckets it draws in.
// The tests are RenderCulling's: GeometryInstance3D.IsInVisibilityRange, Frustum.Intersects, LodSelection.AllowedError.

#include "gpu_scene.slang"

[[vk::binding(0, 0)]] StructuredBuffer<CullView> view;
[[vk::binding(1, 0)]] StructuredBuffer<uint2> groups; // first row, rows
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
static const uint kOnCpu = 4 | 64 | 128 | 256;

bool isInView(float3 lower, float3 upper)
{
    float3 center = (lower + upper) * 0.5;
    float3 extents = (upper - lower) * 0.5;
    for (uint p = 0; p < 6; p++)
    {
        float4 plane = view[0].planes[p];
        if (dot(plane.xyz, center) + plane.w + dot(abs(plane.xyz), extents) < 0.0)
            return false;
    }

    return true;
}

float allowedError(SceneBounds b)
{
    float pixels = view[0].lodPixelScale * b.maxScale;
    if (!(pixels > 0.0) || !(b.lodBias > 0.0) || !(view[0].lodThreshold > 0.0))
        return 0.0;
    if (view[0].perspective != 0)
    {
        float distance = length(view[0].camera - clamp(view[0].camera, b.lower, b.upper));
        if (!(distance > 0.0))
            return 0.0;
        pixels /= distance;
    }

    return view[0].lodThreshold / b.lodBias / pixels;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint index = group.y * kGroupsPerRow + group.x;
    if (index >= push.groups)
        return;
    uint2 rows = groups[index];
    uint item = index * kRows + thread;
    if (thread >= rows.y)
    {
        seen[item] = kUnseen;
        return;
    }

    SceneBounds b = bounds[rows.x + thread];
    CullSet set = sets[b.set];
    float distance = length(view[0].camera - (b.lower + b.upper) * 0.5);
    if ((b.flags & kDrawn) != kDrawn || (b.flags & kOnCpu) != 0 || set.draws == 0
        || (b.begin > 0.0 && distance < b.begin) || (b.end > 0.0 && distance >= b.end)
        || !isInView(b.lower, b.upper))
    {
        seen[item] = kUnseen;
        return;
    }

    float error = set.levels > 1 ? allowedError(b) : 0.0;
    seen[item] = error;
    for (uint d = 0; d < set.draws; d++)
    {
        uint first = set.firstBucket + d * set.levels;
        InterlockedAdd(counts[first + selectLevel(buckets, first, set.levels, error)], 1);
    }
}
