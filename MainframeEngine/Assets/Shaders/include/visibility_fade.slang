// The dithered visibility-range fade (#309, GeometryInstance3D.VisibilityRangeFadeMode.Self): a fading instance draws
// with its fade pair pushed per draw, (fadeIn, fadeOut) from GeometryInstance3D.VisibilityFade, and keeps a fragment
// when its dither threshold t satisfies t < fadeIn && t >= fadeOut. The instance fading in and the one fading out at
// one distance keep complementary pixels (the convention of foliage.slang's distance fade, ADR 0172). Only the fade
// pipelines (specialization constant kFade) discard; every other pipeline keeps its early depth test. Colour and
// prepass shaders take t from alpha_dither.slang's ditherThreshold (TAA turns it into a fade); shadow casters, which
// have no frame block, from the stable Bayer pattern.
#pragma once

// A stable 4 x 4 Bayer threshold in [0, 1) at `pixel` (SV_Position.xy).
float bayerThreshold(float2 pixel)
{
    uint2 q = uint2(floor(pixel)) & 3u;
    static const float kBayer[16] = { 0.0, 8.0, 2.0, 10.0, 12.0, 4.0, 14.0, 6.0, 3.0, 11.0, 1.0, 9.0, 15.0, 7.0, 13.0, 5.0 };
    return (kBayer[q.y * 4u + q.x] + 0.5) / 16.0;
}

// True when a fragment at dither threshold `t` belongs to an instance fading by `fade` = (fadeIn, fadeOut).
bool visibilityFadeKeeps(float2 fade, float t)
{
    return t < fade.x && t >= fade.y;
}

// The fade pair of the mesh colour and prepass pipelines: offset 0 of the scene layout's push range.
struct MeshFadePush
{
    float2 fade;
};

// The fade pair of the shadow casters: offset 80 of the caster layouts' fragment range (past the model matrix and the
// point lights' position and range, so the vertex-only pushes of tree-less casters stay valid).
struct CasterFadePush
{
    [[vk::offset(80)]] float2 fade;
};
