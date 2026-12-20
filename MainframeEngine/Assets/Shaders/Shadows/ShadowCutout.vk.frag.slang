// Directional/spot shadow pass of cutout materials: discards where the material's alpha is below its cutoff, so
// leaves and fences cast their holes. The material set is set 1 of the cutout caster layout.
#define MATERIAL_SET 1
#include "material.slang"
#include "visibility_fade.slang"

[vk::constant_id(0)] const bool kFade = false; // a fading instance (#309)

[[vk::push_constant]] ConstantBuffer<CasterFadePush> casterFade;

[shader("fragment")]
void main([[vk::location(0)]] float2 inUV, float4 fragCoord : SV_Position)
{
    if (kFade && !visibilityFadeKeeps(casterFade.fade, bayerThreshold(fragCoord.xy)))
        discard;
    float2 uv = materialUv(inUV);
    if (materialAlbedo(uv, ddx(uv), ddy(uv)).a < material.params.z)
        discard;
}
