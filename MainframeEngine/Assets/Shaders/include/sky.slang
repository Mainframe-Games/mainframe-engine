// Shared by the sky fragment shaders: SkyEnvironment's push constants (128 bytes, Vulkan's guaranteed minimum) and the view ray of a
// fullscreen-triangle fragment, reconstructed from the per-frame camera (set 0). Sky shaders end with
// applySkyFog(color, ray) (fog.slang: height fog towards the horizon). They also render the sky into the image-based
// lighting cube (SkyRadiance, ADR 0150) through the same camera data, one 90° view per face; sun.z = 1 marks that
// capture, where the sun disk is left out (the directional light already lights with it).
#pragma once

#include "frame.slang"
#include "fog.slang"

struct SkyParams
{
    float4 skyColor;          // rgb = zenith colour (sRGB-authored)
    float4 horizonColor;      // rgb = horizon colour
    float4 groundColor;       // rgb = ground / nadir colour
    float4 sunDirection;      // xyz = world-space direction toward the sun (normalized)
    float4 sunColorIntensity; // rgb = sun colour, a = intensity multiplier
    float4 sun;               // x = cos(sun angular radius), y = horizon sharpness, z = 1 radiance capture (no sun disk),
                              // w = view ray scale for Sky.CustomFov (tan(custom/2) / tan(camera/2); 0 = 1, the camera's)
    float4 night;             // physical only (Sky.Physical.vk.frag): rgb = night glow, a = stars energy
    float4 moon;              // physical only: xyz = direction towards the moon, w = cos(moon angular radius)
};

[[vk::push_constant]] ConstantBuffer<SkyParams> sky;

// World-space view direction through NDC position `ndc` (x, y in [-1, 1]; +y up with the flipped viewport).
float3 skyRay(float2 ndc)
{
    ndc *= sky.sun.w > 0.0 ? sky.sun.w : 1.0; // Godot's sky_custom_fov: the same rays through a wider (or narrower) lens
    float4 viewPos = mul(float4(ndc, kDepthFar, 1.0), frame.invProjection); // on the far plane
    viewPos /= viewPos.w;
    return normalize(mul(viewPos.xyz, (float3x3)frame.invViewRotation));
}
