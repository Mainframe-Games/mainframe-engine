// The depth prepass (ADR 0163) of the trees drawn as cubes (docs/worlds/voxel-trees.md): their depth and motion where the
// kernel drew one, tested against the meshes'.
#include "frame.slang"
#include "voxel_trees.slang"
#define VOXEL_SET 1
#include "voxel_trees_read.slang"

struct FsOut
{
    float2 velocity : SV_Target0;
    float depth : SV_Depth;
};

[shader("fragment")]
FsOut main(float4 fragCoord : SV_Position)
{
    uint2 pixel = pixels[uint(fragCoord.y) * uint(frame.viewport.x) + uint(fragCoord.x)];
    uint id = pixel.x;
    if (id == 0u)
        discard;
    VoxelTree tree = trees[(id >> kVoxelBits) - 1u];
    float4 world = float4(voxelWorld(tree, voxelPlace(cubes[tree.range.x + (id & ((1u << kVoxelBits) - 1u))].x)), 1.0);
    FsOut o;
    o.depth = asfloat(pixel.y);
    o.velocity = velocityFromClip(unjitterClip(mul(world, frame.viewProjection)), mul(world, frame.prevViewProjection));
    return o;
}
