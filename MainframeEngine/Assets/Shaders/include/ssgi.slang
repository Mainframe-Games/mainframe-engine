// Screen-space global illumination (ADR 0444, docs/rendering/screen-space-gi.md): the push block and helpers shared by the
// three passes of SsgiEffect (C#):
//   Post/Ssgi.vk.frag         half resolution: one bounce of diffuse light from the surfaces on screen, a visibility
//                             bitmask per slice (Therrien, Levesque and Gilet 2023) -> rgb irradiance / pi, a linear depth
//   Post/SsgiDenoise.vk.frag  half resolution, twice: 4 x 4 depth-aware blurs, texels 1 then 4 apart
//   Post/SsgiUpsample.vk.frag full resolution: the image at set 0 binding 5 (layer 0 the occlusion as it was, layer 1 the
//                             upsampled light and the view depth it belongs to)
// Half-resolution texel h stands for full-resolution texel 2h, as in gtao.slang.
#pragma once

#include "frame.slang"
#include "depth.slang"

// SsgiEffect.Push (32 bytes).
struct SsgiParams
{
    float4 march;  // x = radius (m), y = the most it covers on screen (pixels), z = thickness (m), w = unused
    float4 filter; // x = denoise tolerance, y = upsample tolerance (both relative to the depth), z = tap spacing (texels), w = unused
};

[[vk::push_constant]] ConstantBuffer<SsgiParams> ssgi;

// The linear depth written for the sky: beyond every radius and blur.
static const float kSsgiSky = 65504.0;

// The view-space position of full-resolution pixel p (integer coordinates) at a depth-buffer value.
float3 ssgiViewPosition(int2 p, float depth)
{
    float2 uv = (float2(p) + 0.5) * frame.viewport.zw;
    float4 q = mul(float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, depth, 1.0), frame.invProjection);
    return q.xyz / q.w;
}
