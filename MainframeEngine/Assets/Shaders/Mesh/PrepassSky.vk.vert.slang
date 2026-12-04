// The sky's velocity in the depth prepass (ADR 0163): a fullscreen triangle at the far plane (kDepthFar, ADR 0288),
// depth-tested EQUAL against the cleared depth, so it covers only the pixels no geometry was drawn into.
#include "depth.slang"

[shader("vertex")]
float4 main(uint vertexIndex : SV_VulkanVertexID) : SV_Position
{
    const float2 positions[3] = { float2(-1.0, -1.0), float2(3.0, -1.0), float2(-1.0, 3.0) };
    return float4(positions[vertexIndex], kDepthFar, 1.0);
}
