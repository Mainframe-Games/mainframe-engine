// StandardMaterial3D (Blinn-Phong, unshaded or PBR): set 0 frame + lights + sky lighting, set 1 shadows, set 2 material.
// Linear HDR output, fogged (fog.slang). Opaque and cutout surfaces take the screen-space AO (ADR 0165; exactly 1
// without SSAO); blended ones are not in the depth prepass, so the AO under them belongs to what is behind. Opaque and
// cutout surfaces apply the decals of their instance's mask (decals.slang, G6.5) before lighting. Fading instances
// dither out (kFade, visibility_fade.slang).
#include "frame.slang"
#include "shadows.slang"
#define MF_SCREEN_REFLECTIONS // ADR 0299
#include "lights.slang"
#include "material.slang"
#include "fog.slang"
#include "terrain_macro.slang"
#include "decals.slang"
#include "alpha_dither.slang"

// AlphaMode of the pipeline: opaque pipelines never discard (early depth test stays on).
[vk::constant_id(0)] const int kAlphaMode = kAlphaOpaque;

// Surfaces with the second vertex stream (MeshExt.vk.vert): the albedo is multiplied by the vertex colour. Without it
// the colour input is a constant white that is never read, so other surfaces shade bit-exactly as before.
[vk::constant_id(1)] const bool kVertexColor = false;

// A fading instance's pipeline (#309, visibility_fade.slang): its pixels dither by the pushed fade pair, prepassed or
// not (the same threshold as the prepass: a coplanar stand-in passes the EQUAL test on the other's pixels too).
[vk::constant_id(2)] const bool kFade = false;

[[vk::push_constant]] ConstantBuffer<MeshFadePush> meshFade;

struct FsIn
{
    [[vk::location(0)]] float3 inWorldPos;
    [[vk::location(1)]] float3 inNormal;
    [[vk::location(2)]] float2 inUV;
    [[vk::location(3)]] float4 inColor; // linear RGBA vertex colour
    [[vk::location(4)]] nointerpolation uint inDecalMask; // G6.5: 0 for blended surfaces and outlines
};

[shader("fragment")]
float4 main(FsIn input, float4 fragCoord : SV_Position, bool frontFacing : SV_IsFrontFace) : SV_Target0
{
    if (kFade && !visibilityFadeKeeps(meshFade.fade, ditherThreshold(fragCoord.xy)))
        discard;
    float2 uv = materialUv(input.inUV);
    float2 duvdx = materialGrad(ddx(uv)); // ADR 0174: the output resolution's mip under upscaling
    float2 duvdy = materialGrad(ddy(uv));
    float3 dpdx = ddx(input.inWorldPos);
    float3 dpdy = ddy(input.inWorldPos);
    float4 albedo = materialAlbedo(uv, duvdx, duvdy);
    if (kVertexColor)
        albedo *= input.inColor;
    if (kAlphaMode == kAlphaCutout && albedo.a < material.params.z)
        discard;

    float3 N = normalize(input.inNormal);
    if (material.flags.z != 0u && !frontFacing)
        N = -N; // double-sided: light the back face with its own normal

    float3 color;
    float ssao = kAlphaMode == kAlphaBlend ? 1.0 : ambientOcclusionAt(fragCoord);
    uint shading = material.flags.y; // uniform: the branches keep derivatives defined

    // The mapped normal and the ORM (every lookup takes explicit gradients, so these run outside the shading branches).
    float3 Nmap = N;
    float3 orm = float3(1.0);
    if (shading != kShadingUnshaded)
        Nmap = materialNormal(N, uv, dpdx, dpdy, duvdx, duvdy);
    if (shading == kShadingPbr)
        orm = materialOrm(uv, duvdx, duvdy);

    // G6.5: decals change the surface before it is lit (the mask is 0 for blended surfaces and outlines).
    DecalSurface decal;
    decal.albedo = albedo.rgb;
    decal.N = Nmap;
    decal.orm = orm;
    decal.emission = float3(0.0);
    uint decalMask = kAlphaMode == kAlphaBlend ? 0u : input.inDecalMask;
    if (decalMask != 0u)
        applyDecals(decalMask, input.inWorldPos, dpdx, dpdy, N, decal);
    albedo.rgb = decal.albedo;

    if (shading == kShadingUnshaded)
    {
        color = albedo.rgb;
    }
    else if (shading == kShadingPbr)
    {
        PbrSurface s;
        s.albedo = albedo.rgb;
        s.ao = decal.orm.x;
        s.roughness = decal.orm.y;
        s.metallic = decal.orm.z;
        s.N = decal.N;
        // ADR 0175: near the ground the surface takes on the terrain below (StandardMaterial3D.TerrainBlend; uniform test).
        if (material.terrainBlend.x > 0.0 && terrainMacroActive())
        {
            float2 macroUv = terrainMacroUv(input.inWorldPos);
            if (all(macroUv > float2(0.0)) && all(macroUv < float2(1.0)))
            {
                TerrainMacroTexel ground = terrainMacroSample(materialSampler, input.inWorldPos, dpdx, dpdy);
                float t = terrainBlendFactor(input.inWorldPos, N, ground.ground, material.terrainBlend.x, material.terrainBlend.y);
                s.albedo = lerp(s.albedo, ground.albedo, t);
                s.roughness = lerp(s.roughness, ground.roughness, t);
                s.metallic *= 1.0 - t;
                s.N = normalize(lerp(s.N, ground.N, t * 0.85));
            }
        }
        color = shadeLightsPbr(s, N, input.inWorldPos, ssao);
    }
    else
    {
        color = shadeLightsBlinnPhong(albedo.rgb, decal.N, N, input.inWorldPos, material.params.x, material.params.y, ssao);
    }

    color += materialEmission(uv, duvdx, duvdy) + decal.emission;
    color = applyFog(color, input.inWorldPos);
    return float4(color, kAlphaMode == kAlphaBlend ? albedo.a : 1.0);
}
