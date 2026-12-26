// A triangle over the whole view, for the fullscreen passes of the trees drawn as cubes (docs/worlds/voxel-trees.md).
[shader("vertex")]
float4 main(uint vertexIndex : SV_VulkanVertexID) : SV_Position
{
    const float2 positions[3] = { float2(-1.0, -1.0), float2(3.0, -1.0), float2(-1.0, 3.0) };
    return float4(positions[vertexIndex], 0.5, 1.0);
}
