// WaterDepth.vk.vert for refracting water: where WaterScene.vk.vert shows the simulated water of a Surf, that water's place and motion (ADR 0449).
#define SURF_PATCH
#include "surf_patch.slang"
#include "water_depth_vertex.slang"

[shader("vertex")]
VsOut main(VsIn input)
{
    return waterDepthVertex(input);
}
