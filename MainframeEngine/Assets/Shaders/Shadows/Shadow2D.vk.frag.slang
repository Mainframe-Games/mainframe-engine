// Depth-only shadow pass: no colour output, the hardware writes the depth. A fading instance's pipeline (#309, kFade)
// dithers it by the pushed fade pair (include/visibility_fade.slang).
#include "visibility_fade.slang"

[vk::constant_id(0)] const bool kFade = false;

[[vk::push_constant]] ConstantBuffer<CasterFadePush> casterFade;

[shader("fragment")]
void main(float4 fragCoord : SV_Position)
{
    if (kFade && !visibilityFadeKeeps(casterFade.fade, bayerThreshold(fragCoord.xy)))
        discard;
}
