// Mesh/MeshDepth.vk.frag for WaterSceneDepth.vk.vert: ground that WaterScene.vk.frag leaves dry keeps its own depth and motion (ADR 0449).
#include "surf_patch.slang"

struct FsIn
{
    [[vk::location(0)]] float2 inUV;
    [[vk::location(1)]] float4 inCurrent;
    [[vk::location(2)]] float4 inPrevious;
    [[vk::location(3)]] float inAlpha;
    [[vk::location(4)]] float2 inBase;
};

[shader("fragment")]
float2 main(FsIn input) : SV_Target0
{
    if (waterOcean() && surfIsDry(surfAt(input.inBase), input.inBase))
        discard;
    return velocityFromClip(input.inCurrent, input.inPrevious);
}
