// What lies behind refracting water (ADR 0173): set 3 of the water-scene pipeline layout (MeshRenderer's, bound only by
// refracting WaterMaterial3D draws and spray cards) is the view's scene copy (WaterSceneTextures in C#), and the push
// block carries the material's refraction, caustic and reflection settings and the view's quality.
//   sceneCopy  R16G16B16A16_SFLOAT mip chain: rgb = HDR scene colour after the opaques, a = linear view depth (m);
//              level 0 exact, further levels box-filtered colour and nearest (minimum) depth, down to 1 texel on the
//              short side (a Hi-Z chain, ADR 0299); the sky is 60 000 m
//   sceneDepth0  R32_SFLOAT, level 0's linear view depth at full precision (ADR 0298); a sampled image, no sampler
// Matrices are frame.slang's (row-major, mul(v, M)); screen UV (0,0) is the top-left (ndcToScreenUv).
#pragma once

#include "frame.slang"
#include "hiz.slang"

[[vk::binding(0, 3)]] Sampler2D sceneCopy;
[[vk::binding(1, 3)]] Texture2D<float> sceneDepth0;

// MeshRenderer.WaterScenePush in C# (112 bytes, vertex + fragment push range at offset 0).
struct WaterScenePush
{
    float4 refraction; // x = strength (1 = water's IOR), y = blur (RefractionRoughness), z = the last level refraction blurs to (5 at most), w = 1 when sceneCopy is the view's
    float4 caustics;   // x = 1 / scale (1/m), y = strength, z = max depth (m), w = 1 for screen-space reflections
    float4 ssr;        // x = Hi-Z iteration budget, y = the height of the still sea of the Surf relative to the render origin, z = max distance (m; 0 = the screen edge), w = thickness (m)
    float4 extra;      // x = the surface's TAA reactivity (scene alpha 1 - x), y = the copy's last level, z = how far SSR's normal is smoothed (1 - ReflectionRipple), w = what the glints lack (1 - GlintStrength)
    float4 surfPlace;  // the Surf in this ocean (surf_patch.slang): xy = its middle's XZ relative to the render origin, zw = its x axis in the world
    float4 surfGrid;   // x = metres along a side (0: there is none), y = cells along a side, z = metres over which it blends in at its sides, w = 1 where there is a beach, also while its water rests
    float4 surfBed;    // the coarse ground around it: xy = its first height's XZ relative to the render origin, z = heights per metre, w = heights along a side (0: there is none)
};

[[vk::push_constant]] ConstantBuffer<WaterScenePush> waterScene;

static const float kSceneSkyDepth = 60000.0; // WaterSceneTextures.SkyDepth

// The copy's linear view depth at a pixel of a level (level 0 in fp32, further levels in the chain's fp16 alpha).
float sceneDepthAt(int2 pixel, int level)
{
    if (level == 0)
        return sceneDepth0.Load(int3(pixel, 0));
    return sceneCopy.Load(int3(pixel, level)).a;
}

// True for an orthographic projection (row-vector: clip.w does not depend on the view depth).
bool sceneIsOrtho()
{
    return frame.projection[2][3] == 0.0;
}

// The view-space position of the point at screen UV `uv` whose linear view depth is `depth` (metres in front).
float3 sceneViewPosition(float2 uv, float depth)
{
    float4 q = mul(float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.5, 1.0), frame.invProjection);
    float3 p = q.xyz / q.w;
    if (sceneIsOrtho())
        return float3(p.xy, -depth);
    return p * (depth / max(-p.z, 1e-6));
}

// Screen UV and linear depth of a view-space point (this frame's projection, jittered like the copy).
float2 sceneUv(float3 viewPos)
{
    float4 clip = mul(float4(viewPos, 1.0), frame.projection);
    return ndcToScreenUv(clip.xy / clip.w);
}

// World position of a view-space point.
float3 sceneWorldPosition(float3 viewPos)
{
    return frame.cameraPosition.xyz + mul(viewPos, (float3x3)frame.invViewRotation);
}

// Interleaved gradient noise (Jimenez 2014) in [0, 1), shifted per TAA sample so the history averages it.
float sceneNoise(float2 pixel)
{
    float2 p = pixel + 5.588238 * frame.temporal.z;
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

// Screen-space reflection (ADR 0173, ADR 0299): the reflected ray from `viewPos` along `R` (view space, unit) is traced
// hierarchically (hiz.slang) over the copy's minimum-depth chain, from level 1 (half resolution) up, to the screen edge
// or `waterScene.ssr.z` metres, within `waterScene.ssr.x` iterations, from a per-pixel jittered start. rgb = the
// reflected scene colour (blurrier with `roughness`, the lit roughness), a = confidence: 0 for a miss, a surface's back
// face or a ray below the horizon, fading at grazing hits, towards the screen edges, at the end of the budget or the
// distance, and with `fadeRoughness`, the material's own roughness (issue #298): the slope variance the ocean adds to
// the lit roughness far away (Toksvig) blurs the reflection, but fading by it left a distant sea only the sky's.
struct SceneCopyDepth : IHizDepth
{
    float depthAt(int2 texel, int level) { return sceneDepthAt(texel, level); }
};

float4 sceneReflection(float3 viewPos, float3 R, float roughness, float fadeRoughness, float2 pixel)
{
    float rough = 1.0 - smoothstep(0.3, 0.6, fadeRoughness);
    // A ray a wave turns below the horizon heads into the water: what the copy holds there is under it (a sea floor),
    // not a reflection. It fades out over ±0.02 of world up.
    float above = smoothstep(-0.02, 0.02, mul(R, (float3x3)frame.invViewRotation).y);
    if (rough * above <= 0.0 || waterScene.refraction.z < 1.0)
        return float4(0.0);

    float cap = waterScene.ssr.z;
    SceneCopyDepth source;
    HizHit hit = hizTrace(source, viewPos, R, cap > 0.0 ? cap : frame.clip.y, 1, int(waterScene.extra.y),
                          int(waterScene.ssr.x), waterScene.ssr.w, sceneNoise(pixel));
    if (hit.confidence <= 0.0)
        return float4(0.0);
    // The trace's finest level is half resolution, whose texels on a silhouette against the sky take the nearer row's
    // depth: a ray passing above a far horizon edge seems to go behind it. Full resolution says it hit the sky.
    int2 full = clamp(int2(hit.uv * frame.viewport.xy), int2(0), int2(frame.viewport.xy) - 1);
    if (sceneDepthAt(full, 0) >= kSceneSkyDepth)
        return float4(0.0);

    float level = min(1.0 + roughness * 4.0, waterScene.refraction.z);
    float3 color = sceneCopy.SampleLevel(hit.uv, level).rgb;
    float2 edge = abs(hit.uv * 2.0 - 1.0);
    float fade = (1.0 - smoothstep(0.85, 1.0, max(edge.x, edge.y))) * (1.0 - smoothstep(0.8, 1.0, hit.spent));
    if (cap > 0.0)
        fade *= 1.0 - smoothstep(0.8, 1.0, hit.t);
    return float4(color, hit.confidence * fade * rough * above);
}
