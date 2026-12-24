// The GPU scene's first pass (docs/rendering/gpu-scene.md): tests every instance of the chunks the CPU listed against their
// view or shadow pass, notes the error a level of detail may have there (kUnseen: not drawn) and counts it into the buckets it draws in.
// The tests are RenderCulling's: GeometryInstance3D.IsInVisibilityRange, Frustum.Intersects, LodSelection.AllowedError.

#include "gpu_scene.slang"
#include "depth.slang"

[[vk::binding(0, 0)]] StructuredBuffer<CullView> views;
[[vk::binding(1, 0)]] StructuredBuffer<CullGroup> groups;
[[vk::binding(2, 0)]] StructuredBuffer<CullSet> sets;
[[vk::binding(3, 0)]] StructuredBuffer<CullBucket> buckets;
[[vk::binding(4, 0)]] StructuredBuffer<SceneBounds> bounds;
[[vk::binding(5, 0)]] RWStructuredBuffer<float> seen;
[[vk::binding(6, 0)]] RWStructuredBuffer<uint> counts; // per bucket: how many
[[vk::binding(7, 0)]] RWStructuredBuffer<uint> nearest; // per set, of the view with texture requests: two distances (GpuSetDistance)
[[vk::binding(8, 0)]] StructuredBuffer<SceneDetail> details;
[[vk::binding(9, 0)]] StructuredBuffer<float> pyramid; // DepthPyramid.vk.comp's, of last frame
[[vk::binding(10, 0)]] StructuredBuffer<SceneModel> models;
[[vk::binding(11, 0)]] StructuredBuffer<uint> moved; // the matrices before this frame's moves, 12 words each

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

// How much farther than the depth in front of it something has to be: more than the rounding of a box that lies in a wall's surface.
static const float kBehind = 1.001;

// Whether everything last frame's view shows where the box was is nearer than the box. Anything it cannot tell counts as seen.
bool isHidden(uint v, float3 lower, float3 upper)
{
    uint levels = views[v].occlusionLevels;
    if (levels == 0)
        return false;
    float2 low = 1e9;
    float2 high = -1e9;
    float nearest = kDepthFar;
    for (uint c = 0; c < 8; c++)
    {
        float3 corner = float3((c & 1) != 0 ? upper.x : lower.x, (c & 2) != 0 ? upper.y : lower.y, (c & 4) != 0 ? upper.z : lower.z)
            - views[v].occlusionOrigin;
        float4 clip = corner.x * views[v].occlusionRows[0] + corner.y * views[v].occlusionRows[1] + corner.z * views[v].occlusionRows[2]
            + views[v].occlusionRows[3];
        if (!(clip.w > 0.0) || clipInsideNear(clip) <= 0.0)
            return false;
        float3 ndc = clip.xyz / clip.w;
        float2 uv = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
        low = min(low, uv);
        high = max(high, uv);
        nearest = nearerDepth(nearest, ndc.z);
    }

    int2 size = views[v].occlusionSize;
    if (any(low < 0.0) || any(high > 1.0))
        return false; // it was partly outside the view
    // A pixel more on each side, for the jitter the depth was drawn with.
    int2 from = max(int2(floor(low * size)) - 1, 0);
    int2 to = min(int2(floor(high * size)) + 1, size - 1);
    uint level = 0;
    while (level < levels && any((to >> (kPyramidShift + level)) - (from >> (kPyramidShift + level)) > 2))
        level++;
    if (level == levels)
        return false;
    uint shift = kPyramidShift + level;
    uint start = views[v].occlusionStarts[level / 4][level % 4];
    int width = (size.x + (1 << shift) - 1) >> shift;
    float behind = nearest * kBehind;
    for (int y = from.y >> shift; y <= to.y >> shift; y++)
        for (int x = from.x >> shift; x <= to.x >> shift; x++)
            if (!isNearer(pyramid[start + y * width + x], behind))
                return false;
    return true;
}

float4 movedWords(uint word)
{
    return float4(asfloat(moved[word]), asfloat(moved[word + 1]), asfloat(moved[word + 2]), asfloat(moved[word + 3]));
}

// Grows the box of an instance that moves by where it was last frame. Else the depth it drew there itself could hide it.
void includeLastPlace(SceneModel m, inout float3 lower, inout float3 upper)
{
    float4 a = movedWords(m.previous);
    float4 b = movedWords(m.previous + 4);
    float4 c = movedWords(m.previous + 8);
    float3x3 now = float3x3(m.m0.xyz, float3(m.m0.w, m.m1.xy), float3(m.m1.zw, m.m2.x));
    float3x3 turn = float3x3(a.xyz, float3(a.w, b.xy), float3(b.zw, c.x)) - now;
    float3 at = m.m2.yzw;
    // A point of the box at p was at p + step + (p - at) now⁻¹ turn. The least the matrix scales by is at least its determinant over the square of the most.
    float reach = length(max(abs(lower - at), abs(upper - at)));
    float most = dot(now[0], now[0]) + dot(now[1], now[1]) + dot(now[2], now[2]);
    float turned = sqrt(dot(turn[0], turn[0]) + dot(turn[1], turn[1]) + dot(turn[2], turn[2]));
    float3 slack = turned > 0.0 ? reach * turned * most / max(abs(determinant(now)), 1e-20) : 0.0;
    float3 step = c.yzw - at;
    lower = min(lower, lower + step - slack);
    upper = max(upper, upper + step + slack);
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
    noteDistance(v, b, detail); // also when hidden: its textures are there when it comes out
    if (views[v].occlusionLevels != 0)
    {
        SceneModel m = models[rows.firstRow + thread];
        if (m.movedFrame == views[v].frame)
            includeLastPlace(m, b.lower, b.upper);
        if (isHidden(v, b.lower, b.upper))
        {
            seen[item] = kUnseen;
            return;
        }
    }

    for (uint i = 0; i < set.lists; i++)
    {
        uint first = set.firstBucket + i * set.levels;
        InterlockedAdd(counts[first + selectLevel(buckets, first, set.levels, error)], 1);
    }
}
