// Render test (docs/rendering/post-processing.md#dlss): a small temporal upscaler in DLSS's place, to check what the engine
// hands one. Each output pixel takes the nearest jittered sample, as far as it is near, and its own history where the motion
// vector says it was, clamped to the samples around it.
//   slangc test_upscaler.slang -target spirv -profile spirv_1_3 -matrix-layout-row-major -entry main -stage compute -o test_upscaler.spv

struct Push
{
    float2 renderSize;
    float2 outputSize;
    float2 jitterPixels;
    float2 motionScale;
    uint reset;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
[[vk::binding(0)]] Texture2D<float4> color;
[[vk::binding(1)]] Texture2D<float> depth;
[[vk::binding(2)]] Texture2D<float2> motion;
[[vk::binding(3)]] Texture2D<float4> history;
[[vk::binding(4)]] SamplerState linearClamp;
[[vk::binding(5)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;
[[vk::binding(6)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> nextHistory;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= uint2(push.outputSize)))
        return;
    float2 uv = (float2(id.xy) + 0.5) / push.outputSize;
    float2 position = uv * push.renderSize + push.jitterPixels; // the geometry moved by the jitter
    int2 last = int2(push.renderSize) - 1;
    int2 nearest = clamp(int2(floor(position)), int2(0), last);

    float3 low = float3(1e9), high = float3(0.0);
    int2 front = nearest;
    float frontDepth = -1.0;
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = clamp(nearest + int2(x, y), int2(0), last);
            float3 c = color[texel].rgb;
            low = min(low, c);
            high = max(high, c);
            if (depth[texel] > frontDepth) // reversed: near is 1
            {
                frontDepth = depth[texel];
                front = texel;
            }
        }
    }

    float3 result;
    if (push.reset != 0)
    {
        result = color.SampleLevel(linearClamp, position / push.renderSize, 0).rgb;
    }
    else
    {
        float2 before = uv + motion[front] * push.motionScale / push.renderSize;
        float3 old = clamp(history.SampleLevel(linearClamp, before, 0).rgb, low, high);
        float2 away = (float2(nearest) + 0.5 - position) * push.outputSize / push.renderSize;
        result = lerp(old, color[nearest].rgb, 0.15 * exp(-4.0 * dot(away, away)));
    }

    output[id.xy] = float4(result, 1.0);
    nextHistory[id.xy] = float4(result, 1.0);
}
