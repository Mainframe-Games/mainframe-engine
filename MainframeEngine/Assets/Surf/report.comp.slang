import mainframe.shallow_water;
// The water of some of the cells for the CPU, which answers WaterQueries from it (SurfReport.cs): the height of the surface, the depth (below 0
// where the ground is dry) and the flow along x and z. It arrives frames later, so the first entry says where the square was.

struct ReportPush
{
    int cells;
    int stride; // cells from one entry to the next, along each side
    int side;   // entries along a side
    int pad;
    int2 moved; // cells from the entity to the middle of the square
};

[[vk::push_constant]] ConstantBuffer<ReportPush> push;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> drift;
RWStructuredBuffer<float4> report;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 entry = int2(id.xy);
    if (any(entry >= push.side))
        return;
    if (all(entry == 0))
        report[0] = float4(push.moved, 0.0, 0.0);
    int2 cell = min(entry * push.stride + push.stride / 2, push.cells - 1);
    report[1 + entry.y * push.side + entry.x] = float4(surface[cell].xy, drift[cell].yz);
}
