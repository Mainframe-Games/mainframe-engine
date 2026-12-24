// The depth pyramid that occlusion culling tests against (docs/rendering/gpu-scene.md#occlusion): each texel holds the farthest depth of
// the pixels under it. Level 0 covers 4x4 pixels a texel, each further one 2x2 texels of the last. A dispatch makes four levels: from the
// depth, or from the last level the dispatch before it made. Sizes round up, so every pixel is under a texel.

#include "depth.slang"

[[vk::binding(0, 0)]] RWStructuredBuffer<float> pyramid; // level after level, row after row
[[vk::binding(1, 0)]] Texture2D<float> depth;

struct Push
{
    uint4 starts; // of the levels made
    uint2 source; // the size of what is read
    uint sourceStart;
    uint block; // how much of it goes into a texel of the first level: 4x4 pixels of the depth, or 2x2 texels
};
[[vk::push_constant]] ConstantBuffer<Push> push;

static const uint kLevels = 4;

groupshared float farthest[8][8];

// The other half of depth.slang's nearerDepth. Here and not there, because a change to that file makes the compiled shaders of every game stale.
float fartherDepth(float a, float b)
{
    return isNearer(a, b) ? b : a;
}

float read(uint2 at)
{
    at = min(at, push.source - 1);
    return push.block == 4 ? depth.Load(int3(int2(at), 0)) : pyramid[push.sourceStart + at.y * push.source.x + at.x];
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID, uint3 local : SV_GroupThreadID)
{
    uint2 size = (push.source + push.block - 1) / push.block;
    float far = kDepthNear;
    if (all(id.xy < size))
    {
        for (uint y = 0; y < push.block; y++)
            for (uint x = 0; x < push.block; x++)
                far = fartherDepth(far, read(id.xy * push.block + uint2(x, y)));
        pyramid[push.starts[0] + id.y * size.x + id.x] = far;
    }

    farthest[local.y][local.x] = far;
    for (uint level = 1; level < kLevels; level++)
    {
        GroupMemoryBarrierWithGroupSync();
        uint span = 1u << level;
        uint next = span >> 1;
        if (((local.x | local.y) & (span - 1)) != 0)
            continue;
        far = fartherDepth(fartherDepth(farthest[local.y][local.x], farthest[local.y][local.x + next]),
            fartherDepth(farthest[local.y + next][local.x], farthest[local.y + next][local.x + next]));
        farthest[local.y][local.x] = far;
        uint2 levelSize = (size + span - 1) / span;
        uint2 at = id.xy / span;
        if (all(at < levelSize))
            pyramid[push.starts[level] + at.y * levelSize.x + at.x] = far;
    }
}
