// Hierarchical screen-space ray tracing (ADR 0299, docs/design/water.md#screen-space-reflections): a view-space ray is
// projected to the screen and walked over a minimum-depth (Hi-Z) chain of linear view depths in metres. Water traces
// its scene copy's alpha (water_scene.slang); opaque PBR traces the prepass depth pyramid (ssr.slang). The depth source
// is generic (IHizDepth), with levels numbered as the water copy's: level 0 is full resolution, level 1 half.
// Matrices are frame.slang's (row-major, mul(v, M)); screen UV (0,0) is the top-left (ndcToScreenUv).
#pragma once

#include "frame.slang"

interface IHizDepth
{
    // The nearest linear view depth (m) over a texel of a level (level L is the screen's size >> L, at least 1).
    float depthAt(int2 texel, int level);
}

struct HizHit
{
    float2 uv;        // screen UV of the hit
    float t;          // where along the capped ray (0 = the origin, 1 = the distance cap)
    float spent;      // the share of the iteration budget used to find it (0 to 1)
    float confidence; // 0 for a miss; fades at grazing angles; 0 where the ray meets a surface from behind
};

// The view-space position of the point at screen UV `uv` whose linear view depth is `depth` (metres in front).
float3 hizViewPosition(float2 uv, float depth)
{
    float4 q = mul(float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.5, 1.0), frame.invProjection);
    float3 p = q.xyz / q.w;
    if (frame.projection[2][3] == 0.0) // orthographic
        return float3(p.xy, -depth);
    return p * (depth / max(-p.z, 1e-6));
}

// Texels of a level of a chain over the screen.
int2 hizLevelSize(int level)
{
    return max(int2(frame.viewport.xy) >> level, int2(1));
}

// The view-space normal of the surface at a texel of `level`, rebuilt from its depth and its neighbours' on the side
// that continues the surface (the smaller depth step, as GTAO does), facing the camera.
float3 hizNormal<D : IHizDepth>(D source, int2 texel, int level)
{
    int2 last = hizLevelSize(level) - 1;
    float2 scale = exp2(float(level)) * frame.viewport.zw;
    float3 c = hizViewPosition((float2(texel) + 0.5) * scale, source.depthAt(texel, level));
    int2 r = min(texel + int2(1, 0), last);
    int2 l = max(texel - int2(1, 0), int2(0));
    int2 d = min(texel + int2(0, 1), last);
    int2 u = max(texel - int2(0, 1), int2(0));
    float3 pr = hizViewPosition((float2(r) + 0.5) * scale, source.depthAt(r, level));
    float3 pl = hizViewPosition((float2(l) + 0.5) * scale, source.depthAt(l, level));
    float3 pd = hizViewPosition((float2(d) + 0.5) * scale, source.depthAt(d, level));
    float3 pu = hizViewPosition((float2(u) + 0.5) * scale, source.depthAt(u, level));
    float3 dx = abs(pr.z - c.z) < abs(c.z - pl.z) ? pr - c : c - pl;
    float3 dy = abs(pd.z - c.z) < abs(c.z - pu.z) ? pd - c : c - pu;
    float3 n = cross(dx, dy);
    float len = length(n);
    if (len < 1e-12)
        return float3(0.0, 0.0, 1.0);
    n /= len;
    return dot(n, c) > 0.0 ? -n : n; // the visible side faces the camera (at the view-space origin)
}

// Traces the ray from `viewPos` along `R` (view space, unit), clipped to the near plane, to `maxDistance` metres and to
// the screen, over the chain from `baseLevel` (the finest level tested) up to `topLevel`:
// - In each cell the ray's depth over the step to the cell's far side is compared with the cell's nearest depth: a
//   step wholly in front advances and goes up a level; otherwise it goes down a level without advancing.
// - At the base level a crossing is a hit: the surface lies within the depths the step swept, less a thickness of
//   `thickness` + 3 % of the depth. A ray passing behind the surface by more than that advances one cell and goes on.
// - After `iterations` iterations a ray still running is a miss. The start is jittered by `noise` (0 to 1) of a base
//   cell; 4 bisection steps between the hit step's ends place the hit.
// - `passBackFaces` (opaque SSR, whose own surface is in the chain): a crossing where the surface faces along the ray
//   (the normal rebuilt from the depths) is passed, not a hit, so a ray leaves the surface it starts on.
// - Back-face test: the hit is kept only where the ray meets the surface's front (the normal rebuilt from the depths),
//   fading over grazing angles, so rays that would need a surface's back face miss.
HizHit hizTrace<D : IHizDepth>(D source, float3 viewPos, float3 R, float maxDistance, int baseLevel, int topLevel,
                                int iterations, float thickness, float noise, bool passBackFaces = false)
{
    HizHit miss = { float2(0.0), 0.0, 0.0, 0.0 };
    if (R.z > 1e-4)
        maxDistance = min(maxDistance, (-frame.clip.x * 1.5 - viewPos.z) / R.z); // stop before the near plane
    if (maxDistance <= 0.0)
        return miss;

    // The segment in pixels of level 0, with 1/w and z/w to interpolate the depth perspective-correctly.
    float3 end = viewPos + R * maxDistance;
    float4 clip0 = mul(float4(viewPos, 1.0), frame.projection);
    float4 clip1 = mul(float4(end, 1.0), frame.projection);
    float k0 = 1.0 / clip0.w;
    float k1 = 1.0 / clip1.w;
    float2 size = frame.viewport.xy;
    float2 p0 = ndcToScreenUv(clip0.xy * k0) * size;
    float2 p1 = ndcToScreenUv(clip1.xy * k1) * size;
    float z0 = viewPos.z * k0;
    float z1 = end.z * k1;
    float2 d = p1 - p0;
    float longest = max(abs(d.x), abs(d.y));
    if (longest < 0.5)
        return miss; // less than a pixel on screen

    // Leave the screen no later than its edge.
    float reach = 1.0;
    if (d.x > 1e-6) reach = min(reach, (size.x - p0.x) / d.x);
    if (d.x < -1e-6) reach = min(reach, -p0.x / d.x);
    if (d.y > 1e-6) reach = min(reach, (size.y - p0.y) / d.y);
    if (d.y < -1e-6) reach = min(reach, -p0.y / d.y);
    reach = saturate(reach);

    float2 invD = float2(abs(d.x) > 1e-6 ? 1.0 / d.x : 1e12, abs(d.y) > 1e-6 ? 1.0 / d.y : 1e12);
    float2 ahead = step(0.0, d); // the cell side the ray leaves through
    float nudge = 0.01 / longest; // a hundredth of a pixel, in t
    float t = noise * exp2(float(baseLevel)) / longest;
    int level = baseLevel;
    float hitLo = -1.0;
    float hitHi = -1.0;
    int i = 0;
    for (; i < iterations; i++)
    {
        if (t >= reach)
            break;
        float cellSize = exp2(float(level));
        float2 cell = floor((p0 + d * (t + nudge)) / cellSize);
        float2 crossing = ((cell + ahead) * cellSize - p0) * invD;
        float exit = min(min(crossing.x, crossing.y), reach);
        exit = max(exit, t + nudge);
        float zA = -lerp(z0, z1, t) / lerp(k0, k1, t);
        float zB = -lerp(z0, z1, exit) / lerp(k0, k1, exit);
        float rayNear = min(zA, zB);
        float rayFar = max(zA, zB);
        float sceneZ = source.depthAt(clamp(int2(cell), int2(0), hizLevelSize(level) - 1), level);
        if (rayFar < sceneZ)
        {
            t = exit; // wholly in front of the cell's nearest surface
            level = min(level + 1, topLevel);
        }
        else if (level > baseLevel)
        {
            level--;
        }
        else if (sceneZ > rayNear - (thickness + 0.03 * rayFar) &&
                 !(passBackFaces && dot(hizNormal(source, clamp(int2(cell), int2(0), hizLevelSize(level) - 1), level), R) >= 0.0))
        {
            hitLo = t;
            hitHi = exit;
            break;
        }
        else
        {
            t = exit; // behind the surface by more than the thickness (or a passed back face): go on
        }
    }

    if (hitHi < 0.0)
        return miss;

    // Bisection between the hit step's ends, at the base level.
    int2 baseSize = hizLevelSize(baseLevel);
    float baseScale = exp2(-float(baseLevel));
    for (int j = 0; j < 4; j++)
    {
        float mid = 0.5 * (hitLo + hitHi);
        float rayZ = -lerp(z0, z1, mid) / lerp(k0, k1, mid);
        int2 texel = clamp(int2((p0 + d * mid) * baseScale), int2(0), baseSize - 1);
        if (rayZ > source.depthAt(texel, baseLevel))
            hitHi = mid;
        else
            hitLo = mid;
    }

    float2 pixel = p0 + d * hitHi;
    int2 texel = clamp(int2(pixel * baseScale), int2(0), baseSize - 1);
    float3 N = hizNormal(source, texel, baseLevel);
    HizHit hit;
    hit.uv = saturate(pixel / size);
    hit.t = hitHi;
    hit.spent = float(i) / float(max(iterations, 1));
    hit.confidence = smoothstep(0.0, 0.15, -dot(N, R));
    return hit;
}
