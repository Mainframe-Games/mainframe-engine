// Depth prepass (ADR 0163): writes the velocity (R16G16_SFLOAT, screen-UV motion: previousUv = uv - velocity) of
// opaque and cutout surfaces; the depth is the pass's. Cutout materials alpha-test exactly as their colour shaders do
// (Mesh.vk.frag, Foliage.vk.frag: the albedo × the vertex colour's alpha against the cutoff), so the scene pass can
// skip its own discard and keep only what the prepass kept (an EQUAL depth test). Dithered foliage (AlphaDither, with
// TAA's jitter) dithers here exactly as Foliage.vk.frag does (include/alpha_dither.slang), and so do fading instances
// (kFade, include/visibility_fade.slang). Set 2 is the material.
#include "frame.slang"
#include "material.slang"
#include "alpha_dither.slang"

[vk::constant_id(0)] const int kAlphaMode = kAlphaOpaque;

// The vertex colour's alpha multiplies the albedo's (MeshDepthExt.vk.vert, FoliageDepth.vk.vert).
[vk::constant_id(1)] const bool kVertexColor = false;

// A fading instance (#309): dithered here and again, at the same threshold, in the scene pass.
[vk::constant_id(2)] const bool kFade = false;

[[vk::push_constant]] ConstantBuffer<MeshFadePush> meshFade;

struct FsIn
{
    [[vk::location(0)]] float2 inUV;
    [[vk::location(1)]] float4 inCurrent;
    [[vk::location(2)]] float4 inPrevious;
    [[vk::location(3)]] float inAlpha;
};

[shader("fragment")]
float2 main(FsIn input, float4 fragCoord : SV_Position) : SV_Target0
{
    if (kFade && !visibilityFadeKeeps(meshFade.fade, ditherThreshold(fragCoord.xy)))
        discard;
    if (kAlphaMode == kAlphaCutout)
    {
        float2 uv = materialUv(input.inUV);
        // Unbiased gradients (ADR 0174): with the frame block read here, MoltenVK's compile of this alpha test drifted from
        // the colour shaders' at native resolution (0.6 % of tree-forest's leaf-edge pixels); upscaled, the prepass tests
        // coverage at the render resolution's mip while the colour pass samples the biased one.
        float alpha = materialAlbedo(uv, ddx(uv), ddy(uv)).a;
        if (kVertexColor)
            alpha *= input.inAlpha;
        if (!cutoutKeeps(alpha, material.params.z, fragCoord.xy))
            discard;
    }

    return velocityFromClip(input.inCurrent, input.inPrevious);
}
