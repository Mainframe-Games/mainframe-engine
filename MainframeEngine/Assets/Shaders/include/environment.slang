// Image-based lighting from the world's sky (SkyRadiance in C#, ADR 0150). The maps live in the per-frame set 0 next to
// the camera and lights, written per frame slot and view for the view's world (FrameContext):
//   b2 radiance cube array (ADR 0307): cube 0 the sky prefiltered with GGX, cubes 1..N the world's reflection probes
//      (ReflectionProbeAtlas, prefiltered the same way); mip m holds perceptual roughness m / kRadianceMaxMip
//   b3 irradiance cube: the sky convolved with a cosine lobe and divided by π (an ambient colour per normal)
//   b4 BRDF LUT: the split-sum scale (r) and bias (g) of F0; u = N·V, v = perceptual roughness (BrdfLut in C#)
// Worlds without a baked sky bind a 1×1 black cube; the flags then make the helpers fall back to lights.ambientColor.
// Three combined samplers: the fragment stage stays within MoltenVK's 16 (shadows 6, material 1 sampler + 4 images).
#pragma once

#include "frame.slang"
#include "lights_data.slang"

// Defined once the radiance cube is declared: fog.slang samples it for the aerial perspective only when it is.
#define MF_RADIANCE_MAP 1

[[vk::binding(2, 0)]] SamplerCubeArray radianceMap;
[[vk::binding(3, 0)]] SamplerCube irradianceMap;
[[vk::binding(4, 0)]] Sampler2D   brdfLut;

// SkyRadiance.RadianceMips - 1 in C#.
static const float kRadianceMaxMip = 5.0;

// Diffuse ambient light arriving around N, in ambient-colour units (a white Lambert surface shows it as is).
float3 iblDiffuse(float3 N)
{
    if ((environmentFlags() & kEnvSkyDiffuse) != 0u)
        return irradianceMap.SampleLevel(N, 0.0).rgb * lights.ambientColor.w;
    return lights.ambientColor.rgb;
}

// Sky radiance around the reflection vector R, blurred for a perceptual roughness (0 = mirror, 1 = fully rough).
float3 iblSpecular(float3 R, float roughness)
{
    uint flags = environmentFlags();
    if ((flags & kEnvNoSpecular) != 0u)
        return float3(0.0);
    if ((flags & kEnvSkySpecular) != 0u)
        return radianceMap.SampleLevel(float4(R, 0.0), saturate(roughness) * kRadianceMaxMip).rgb;
    return lights.ambientColor.rgb; // no sky: a uniform environment of the ambient colour
}

// Split-sum environment BRDF: reflected light = iblSpecular(R, r) × (F0 × x + y).
float2 iblBrdf(float NdotV, float roughness)
{
    return brdfLut.SampleLevel(float2(saturate(NdotV), saturate(roughness)), 0.0).rg;
}

// The reflection probe at worldPos (ADR 0307): the first of frame.reflectionProbes (smaller boxes first) whose box holds
// the point, its prefiltered capture around R (parallax-corrected against the box when its bit in the mask is set) ×
// its intensity in rgb, and in a its weight: 1 inside, falling to 0 over the blend distance at the box's edge. 0 outside
// every box, without probes, and with reflected light disabled. Blend it over the sky's reflection, before SSR.
float4 reflectionProbe(float3 worldPos, float3 R, float roughness)
{
    uint count = uint(frame.reflectionProbeInfo.x);
    if (count == 0u || (environmentFlags() & kEnvNoSpecular) != 0u)
        return float4(0.0);
    uint boxMask = uint(frame.reflectionProbeInfo.y);
    for (uint i = 0u; i < count; i++)
    {
        float4 lo = frame.reflectionProbes[3u * i];
        float4 hi = frame.reflectionProbes[3u * i + 1u];
        float3 inside = min(worldPos - lo.xyz, hi.xyz - worldPos);
        float edge = min(inside.x, min(inside.y, inside.z));
        if (edge < 0.0)
            continue;
        float4 at = frame.reflectionProbes[3u * i + 2u];
        float3 dir = R;
        if ((boxMask & (1u << i)) != 0u)
        {
            // Lagarde's box projection: where R leaves the box, seen from the capture position.
            float3 safeR = float3(abs(R.x) < 1e-5 ? 1e-5 : R.x, abs(R.y) < 1e-5 ? 1e-5 : R.y, abs(R.z) < 1e-5 ? 1e-5 : R.z);
            float3 exits = max((hi.xyz - worldPos) / safeR, (lo.xyz - worldPos) / safeR);
            float t = min(exits.x, min(exits.y, exits.z));
            dir = worldPos + R * t - at.xyz;
        }
        float weight = hi.w > 0.0 ? saturate(edge / hi.w) : 1.0;
        float3 radiance = radianceMap.SampleLevel(float4(dir, lo.w), saturate(roughness) * kRadianceMaxMip).rgb;
        return float4(radiance * at.w, weight);
    }
    return float4(0.0);
}
