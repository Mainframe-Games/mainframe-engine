// Refracting WaterMaterial3D (WaterScene.vk.frag): Water.vk.vert, and an ocean takes the shape of the simulated water of a Surf (ADR 0449).
#define SURF_PATCH
#include "surf_patch.slang"
#include "water_vertex.slang"

[shader("vertex")]
VsOut main(VsIn input)
{
    return waterVertex(input);
}
