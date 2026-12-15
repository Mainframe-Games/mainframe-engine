// Screen-space reflections on opaque PBR surfaces (ADR 0299, docs/design/screen-space-reflections.md): the reflected
// ray is traced (hiz.slang) over this frame's Hi-Z pyramid of the depth prepass, and where it hits, last frame's colour
// is read at the hit's reprojected position. Both live in one half-resolution R16G16B16A16 chain at set 0 binding 10
// (rgb last frame's colour, a this frame's nearest linear depth; ScreenSpaceReflections in C#): chain level k is hiz
// level k + 1. Included by lights.slang only where MF_SCREEN_REFLECTIONS is defined (Mesh.vk.frag, spatial shaders).
#pragma once

#include "frame.slang"
#include "hiz.slang"

[[vk::binding(10, 0)]] Texture2D<float4> ssrScene;

struct SsrChainDepth : IHizDepth
{
    float depthAt(int2 texel, int level) { return ssrScene.Load(int3(texel, level - 1)).a; }
};

// Interleaved gradient noise (Jimenez 2014): the trace's start jitter per pixel.
float ssrNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))));
}

// Last frame's colour at screen UV `uv` from chain level `level`: four Loads, blended bilinearly.
float3 ssrHistory(float2 uv, int level)
{
    int2 size = hizLevelSize(level + 1);
    int2 last = size - 1;
    float2 p = uv * float2(size) - 0.5;
    float2 f = frac(p);
    int2 i = int2(floor(p));
    float3 a = ssrScene.Load(int3(clamp(i, int2(0), last), level)).rgb;
    float3 b = ssrScene.Load(int3(clamp(i + int2(1, 0), int2(0), last), level)).rgb;
    float3 c = ssrScene.Load(int3(clamp(i + int2(0, 1), int2(0), last), level)).rgb;
    float3 d = ssrScene.Load(int3(clamp(i + int2(1, 1), int2(0), last), level)).rgb;
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// The screen-space reflection along world direction `R` from `worldPos` on a surface of `roughness`: rgb the reflected
// radiance, a how much of it replaces the sky's or the probes' reflection (0 off, missed, too rough or off screen).
float4 screenReflection(float3 worldPos, float3 R, float roughness)
{
    // x = iterations, y = thickness, z = distance cap (0: the screen edge), w = the chain's levels (0: off).
    float4 trace = frame.screenReflections;
    float2 fade = frame.screenReflectionsFade.xy;
    if (trace.w < 1.0 || roughness >= fade.y || frame.temporal.y < 0.5)
        return float4(0.0);

    float3 viewPos = mul(float4(worldPos, 1.0), frame.view).xyz;
    float3 viewR = normalize(mul(float4(R, 0.0), frame.view).xyz);
    float4 clip = mul(float4(worldPos, 1.0), frame.viewProjection);
    float2 pixel = ndcToScreenUv(clip.xy / clip.w) * frame.viewport.xy;
    SsrChainDepth source;
    HizHit hit = hizTrace(source, viewPos, viewR, trace.z > 0.0 ? trace.z : frame.clip.y, 1, int(trace.w),
                          int(trace.x), trace.y, ssrNoise(pixel), true); // leave its own surface
    if (hit.confidence <= 0.0)
        return float4(0.0);

    // Where the hit was last frame: its world position through last frame's view-projection (camera motion only).
    int2 baseSize = hizLevelSize(1);
    float depth = source.depthAt(clamp(int2(hit.uv * float2(baseSize)), int2(0), baseSize - 1), 1);
    float3 hitView = hizViewPosition(hit.uv, depth);
    float3 hitWorld = mul(float4(hitView, 0.0), frame.invViewRotation).xyz + frame.cameraPosition.xyz;
    float4 previous = mul(float4(hitWorld, 1.0), frame.prevViewProjection);
    if (previous.w <= 0.0)
        return float4(0.0);
    float2 uv = ndcToScreenUv(previous.xy / previous.w);
    float2 edge = abs(uv * 2.0 - 1.0);
    if (max(edge.x, edge.y) >= 1.0)
        return float4(0.0);

    float3 color = ssrHistory(uv, min(int(roughness * 4.0), int(trace.w) - 1));
    float2 hitEdge = abs(hit.uv * 2.0 - 1.0);
    float weight = hit.confidence
        * (1.0 - smoothstep(0.85, 1.0, max(max(edge.x, edge.y), max(hitEdge.x, hitEdge.y))))
        * (1.0 - smoothstep(0.8, 1.0, hit.spent))
        * (1.0 - smoothstep(fade.x, fade.y, roughness));
    if (trace.z > 0.0)
        weight *= 1.0 - smoothstep(0.8, 1.0, hit.t);
    return float4(color, weight);
}
