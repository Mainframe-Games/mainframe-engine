// Render test (docs/shaders/compute.md#textures): reads what the pass before it wrote into the texture and marks the crests in w,
// on the half where x < size / 2 only.

struct Push
{
    uint size;
    float above;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    float4 texel = surface[id.xy];
    texel.w = id.x < push.size / 2 && texel.x > push.above ? 1.0 : 0.0;
    surface[id.xy] = texel;
}
