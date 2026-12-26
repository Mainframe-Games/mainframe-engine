// Render test (docs/shaders/compute.md#textures): a ring wave whose phase is the frame's, written as height (x), slope (y, z)
// and nothing in w.

struct Push
{
    uint size;
    float phase;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    float2 p = (float2(id.xy) + 0.5) / float(push.size) * 2.0 - 1.0;
    float r = max(length(p), 1e-3);
    float fade = saturate(1.0 - r);
    float angle = r * 14.0 - push.phase;
    float slope = (cos(angle) * 14.0 * fade - sin(angle)) * 0.12;
    surface[id.xy] = float4(sin(angle) * fade * 0.12, slope * p / r, 0.0);
}
