// Point-light shadow pass of cutout materials: the alpha test of ShadowCutout.vk.frag, then the linear distance of
// ShadowPoint.vk.frag.
#define MATERIAL_SET 1
#include "material.slang"

#include "visibility_fade.slang"

struct PC
{
    float4x4 model;
    float4   lightPosRange; // xyz = light world position, w = range
    float2   fade;          // a fading instance's pair (#309; the fragment-only range at 80)
};

[vk::constant_id(0)] const bool kFade = false; // a fading instance (#309)

[[vk::push_constant]] ConstantBuffer<PC> pc;

[shader("fragment")]
float main([[vk::location(0)]] float3 inFragWorldPos, [[vk::location(1)]] float2 inUV, float4 fragCoord : SV_Position) : SV_Depth
{
    if (kFade && !visibilityFadeKeeps(pc.fade, bayerThreshold(fragCoord.xy)))
        discard;
    float2 uv = materialUv(inUV);
    if (materialAlbedo(uv, ddx(uv), ddy(uv)).a < material.params.z)
        discard;
    return length(inFragWorldPos - pc.lightPosRange.xyz) / pc.lightPosRange.w;
}
