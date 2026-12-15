// Level 0 of the opaque screen-space reflection chain's depth (ADR 0299, ScreenSpaceReflections in C#): per
// half-resolution texel the nearest of the 2 × 2 prepass depths under it, as a linear view depth in metres (the sky:
// 60000, WaterSceneTextures.SkyDepth), into the chain's alpha. The pipeline writes alpha only: rgb keeps last frame's
// colour. Further levels are Water/SceneDownsample's minimum. Paired with Post/Fullscreen.vk.vert.
#include "depth.slang"

[[vk::binding(0, 0)]] Sampler2D sceneDepth; // the prepass depth (reversed)

struct SsrPyramidPush
{
    float4 projection; // the view's projection M33, M43, M34, M44 (row vectors): view z from a depth value
};

[[vk::push_constant]] ConstantBuffer<SsrPyramidPush> push;

static const float kSkyDepth = 60000.0;

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    uint width, height;
    sceneDepth.GetDimensions(width, height);
    int2 last = int2(width, height) - 1;
    int2 p = int2(fragCoord.xy) * 2;
    float d = nearerDepth(
        nearerDepth(sceneDepth.Load(int3(min(p, last), 0)).r, sceneDepth.Load(int3(min(p + int2(1, 0), last), 0)).r),
        nearerDepth(sceneDepth.Load(int3(min(p + int2(0, 1), last), 0)).r, sceneDepth.Load(int3(min(p + int2(1, 1), last), 0)).r));
    float z = kSkyDepth;
    if (!isSky(d))
    {
        // d = (z M33 + M43) / (z M34 + M44), solved for the view z (negative in front; orthographic too).
        float4 m = push.projection;
        float viewZ = (m.y - d * m.w) / (d * m.z - m.x);
        z = clamp(-viewZ, 0.0, kSkyDepth);
    }
    return float4(0.0, 0.0, 0.0, z);
}
