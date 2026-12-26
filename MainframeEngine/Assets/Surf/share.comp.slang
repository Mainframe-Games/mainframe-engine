import mainframe.shallow_water;
// Packs what the other passes drew for shaders into one buffer, which the engine's ocean and terrain read (include/surf_cells.slang).

[[vk::push_constant]] ConstantBuffer<WaterPush> push;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> drift;
RWStructuredBuffer<uint4> shared;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= uint(push.cells)))
        return;
    float4 above = surface[id.xy];
    float4 along = drift[id.xy];
    shared[id.y * push.cells + id.x] = uint4(packHalf2x16(above.xy), packHalf2x16(above.zw), packHalf2x16(along.xy), packHalf2x16(along.zw));
}
