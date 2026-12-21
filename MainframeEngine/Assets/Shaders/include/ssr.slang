// Screen-space reflections on opaque PBR surfaces (ADR 0299, docs/rendering/screen-space-reflections.md): the lit shaders'
// half. Set 0 binding 10 is the view's half-resolution two-layer chain (ScreenSpaceReflections in C#): layer 0 rgb last
// frame's colour, a this frame's nearest linear depth; layer 1 the reflection Post/SsrTrace traced this frame at half
// resolution (rgb the reflected colour × the confidence, a the confidence), with box-filtered levels for rougher
// surfaces. Here it is upsampled with depth-aware weights (taps whose depth differs from the shaded point's are left out)
// and faded by roughness. Included by lights.slang only where MF_SCREEN_REFLECTIONS is defined (Mesh.vk.frag, spatial
// shaders).
#pragma once

#include "frame.slang"

[[vk::binding(10, 0)]] Texture2DArray<float4> ssrScene;

// The screen-space reflection for the point `worldPos` on a surface of `roughness` (`R` is unused: the trace rebuilt
// the normal from depth): rgb the reflected radiance, a how much of it replaces the sky's or the probes' reflection
// (0 off, missed, too rough, or no tap at this depth).
float4 screenReflection(float3 worldPos, float3 R, float roughness)
{
    // w = the chain's levels (0: off); fade x..y = the roughness fade.
    float levels = frame.screenReflections.w;
    float2 fade = frame.screenReflectionsFade.xy;
    if (levels < 1.0 || roughness >= fade.y || frame.temporal.y < 0.5)
        return float4(0.0);

    float depth = -mul(float4(worldPos, 1.0), frame.view).z;
    float4 clip = mul(float4(worldPos, 1.0), frame.viewProjection);
    float2 uv = ndcToScreenUv(clip.xy / clip.w);
    int level = min(int(roughness * 4.0), int(levels) - 1);
    int2 size = max(int2(frame.viewport.xy) >> (level + 1), int2(1));
    int2 last = size - 1;
    float2 p = uv * float2(size) - 0.5;
    float2 f = frac(p);
    int2 i = int2(floor(p));
    float tolerance = 0.1 * depth + 0.1;
    float4 sum = float4(0.0);
    float total = 0.0;
    [unroll]
    for (int k = 0; k < 4; k++)
    {
        int2 o = int2(k & 1, k >> 1);
        int2 t = clamp(i + o, int2(0), last);
        float bilinear = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        float w = bilinear * saturate(1.0 - abs(ssrScene.Load(int4(t, 0, level)).a - depth) / tolerance);
        sum += ssrScene.Load(int4(t, 1, level)) * w;
        total += w;
    }
    if (total <= 1e-4)
        return float4(0.0);
    sum /= total;
    if (sum.a <= 1e-4)
        return float4(0.0);
    return float4(sum.rgb / sum.a, sum.a * (1.0 - smoothstep(fade.x, fade.y, roughness)));
}
