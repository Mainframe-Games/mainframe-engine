// Depth and velocity of batched Label3D glyphs (Text3DRenderer; the prepass's translucent pass, after the scene pass and
// before TAA resolves): the label's own motion vector (R16G16_SFLOAT, previousUv = uv - velocity) where the glyph covers
// the pixel, so TAA reprojects text by the text's motion and not by what is behind it. Discards below the cutoff: a
// cutout's own (what its colour pass kept), for blended text Text3DRenderer.VelocityThreshold. The depth is the pass's.
#include "text3d.slang"

struct FsIn
{
    [[vk::location(0)]] float4 current;
    [[vk::location(1)]] float2 uv;
    [[vk::location(2)]] nointerpolation float4 color;
    [[vk::location(3)]] nointerpolation uint page;
    [[vk::location(4)]] float4 previous;
};

[shader("fragment")]
float2 main(FsIn input) : SV_Target0
{
    if (input.color.a * samplePage(input.page, input.uv).a < pc.cutoff)
        discard;
    return velocityFromClip(input.current, input.previous);
}
