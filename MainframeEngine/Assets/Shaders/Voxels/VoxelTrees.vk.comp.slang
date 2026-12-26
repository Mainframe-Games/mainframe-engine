// Draws the cubes of one tree into two buffers of the size of the view (docs/worlds/voxel-trees.md), one thread per cube: no triangles,
// so that a cube of a pixel costs an atomic or two. It runs twice for all trees, with a barrier between: first the nearest
// depth of every pixel, then the cube that has it. That needs only 32-bit atomics, which every device has.
#include "voxel_trees.slang"

struct VoxelPush
{
    float4x4 viewProjection;
    float2 viewport; // pixels
    float pixels;    // a length of 1 m at a distance of 1 m, in pixels
    uint tree;
    uint pass;       // 0: the depth, 1: which cube
};

[[vk::binding(0, 0)]] StructuredBuffer<uint2> cubes;
[[vk::binding(1, 0)]] StructuredBuffer<VoxelTree> trees;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> depths;
[[vk::binding(3, 0)]] RWStructuredBuffer<uint> ids;
[[vk::push_constant]] ConstantBuffer<VoxelPush> push;

static const int kLargest = 6; // pixels: a cube is not drawn larger

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    VoxelTree tree = trees[push.tree];
    if (id.x >= tree.range.y)
        return;
    uint word = cubes[tree.range.x + id.x].x;
    if (tree.row1.w < 1.0 && voxelHash(word) >= tree.row1.w)
        return;
    float4 clip = mul(float4(voxelWorld(tree, voxelPlace(word)), 1.0), push.viewProjection);
    if (clip.w <= 0.0 || clip.z <= 0.0 || clip.z >= clip.w)
        return;

    // The pixels whose centres the cube's square covers; at least the one its middle is in.
    float2 ndc = clip.xy / clip.w;
    float2 middle = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5) * push.viewport; // row 0 is NDC +Y
    float reach = min(0.55 * tree.row0.w * push.pixels / clip.w, 0.5 * float(kLargest));
    int2 from = int2(ceil(middle - reach - 0.5));
    int2 to = int2(floor(middle + reach - 0.5));
    int2 own = int2(floor(middle));
    from = max(min(from, own), int2(0, 0));
    to = min(max(to, own), int2(push.viewport) - 1);

    uint depth = asuint(clip.z / clip.w); // reversed (ADR 0288): nearer is larger, also as bits
    uint width = uint(push.viewport.x);
    for (int y = from.y; y <= to.y; y++)
    {
        for (int x = from.x; x <= to.x; x++)
        {
            uint pixel = uint(y) * width + uint(x);
            if (push.pass == 0u)
            {
                if (depths[pixel] < depth) // most are hidden, and to look is cheaper
                    InterlockedMax(depths[pixel], depth);
            }
            else if (depths[pixel] == depth)
                InterlockedMax(ids[pixel], voxelId(push.tree, id.x)); // the same one each time, of two at one depth
        }
    }
}
