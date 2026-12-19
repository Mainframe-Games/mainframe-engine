// A fullscreen copy of a scene-sized HDR image into the scene colour (ADR 0163: PostEffectContext.CopyToSceneColor), one
// texel per pixel, or the average of each 2 x 2 block of an image twice the size (ADR 0304: TAA's supersampled history).
// Paired with Fullscreen.vk.vert.
[[vk::binding(0, 0)]] Sampler2D source; // bilinear

struct CopyParams
{
    float2 rcpTargetSize;
};

[[vk::push_constant]] ConstantBuffer<CopyParams> pc;

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    // The target pixel's centre: a texel centre of a same-size source (exact), the middle of a 2 x 2 block of a 2x one.
    return source.SampleLevel(fragCoord.xy * pc.rcpTargetSize, 0.0);
}
