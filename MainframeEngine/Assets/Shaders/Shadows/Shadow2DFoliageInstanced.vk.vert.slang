// FoliageMaterial3D directional/spot shadow casters (ADR 0151): Shadow2DCutoutInstanced plus the foliage wind, so the
// shadows sway with the leaves. Custom0 comes from the second vertex stream (binding 2, location 6); the wind, time and
// camera are push constants (include/foliage_caster.slang: the caster layouts' set 0 is the light matrix, not the
// frame); the material (its wind scales, its per-instance visibility range, ADR 0172) is set 1, as for every cutout
// caster. Pairs with ShadowCutout.vk.frag.
#define MATERIAL_SET 1
#include "material.slang"
#include "foliage.slang"
#include "foliage_caster.slang"
#include "wind.slang"

struct LightVP
{
    float4x4 lightViewProj;
    float4 renderOrigin; // xyz: FrameData.renderOrigin (the wind's noise is fixed to the world)
};

[[vk::binding(0, 0)]] ConstantBuffer<LightVP> lvp;

struct VsIn
{
    [[vk::location(0)]] float3 inPosition;
    [[vk::location(1)]] float4 inModel0;
    [[vk::location(2)]] float4 inModel1;
    [[vk::location(3)]] float4 inModel2;
    [[vk::location(4)]] float4 inModel3;
    [[vk::location(5)]] float2 inUV;
    [[vk::location(6)]] float4 inCustom0;
    [[vk::location(7)]] float4 inCustom1; // hierarchical wind pivots (binding 4, ADR 0172)
    [[vk::location(8)]] float4 inCustom2;
};

struct VsOut
{
    float4 position : SV_Position;
    [[vk::location(0)]] float2 outUV;
};

[shader("vertex")]
VsOut main(VsIn input)
{
    VsOut o = (VsOut)0;
    if (!casterInstanceVisible(input.inModel3.xyz, input.inModel1.xyz))
    {
        o.position = kCollapsedPosition; // before the wind (ADR 0172)
        return o;
    }

    float4x4 model = float4x4(input.inModel0, input.inModel1, input.inModel2, input.inModel3);
    float4 worldPos = mul(float4(input.inPosition, 1.0), model);
    worldPos.xyz = windPosition(worldPos.xyz, model, input.inCustom0, input.inCustom1, input.inCustom2, input.inUV, pc.wind,
                                pc.windParams, pc.time.x, foliageWindStrength(), foliageBranchBend(), foliageTrunkSway(), lvp.renderOrigin.xyz);
    o.outUV = input.inUV;
    o.position = mul(worldPos, lvp.lightViewProj);
    return o;
}
