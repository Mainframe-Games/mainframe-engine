// The depth and motion of WaterMaterial3D for an upscaler (docs/rendering/post-processing.md#dlss). With Mesh/MeshDepth.vk.frag.
#include "water_depth_vertex.slang"

[shader("vertex")]
VsOut main(VsIn input)
{
    return waterDepthVertex(input);
}
