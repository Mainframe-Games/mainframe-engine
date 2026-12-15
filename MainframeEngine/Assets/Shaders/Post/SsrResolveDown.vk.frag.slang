// A further level of the opaque screen-space reflections (ADR 0299, ScreenSpaceReflections in C#, layer 1): the mean of
// the 2 × 2 texels of the previous level, all four channels (rgb the reflected colour × the confidence, a the
// confidence), so a rougher surface reads a wider, softer reflection. Paired with Post/Fullscreen.vk.vert.
[[vk::binding(0, 0)]] Sampler2D source; // the previous level (a one-level view)

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    uint width, height;
    source.GetDimensions(width, height);
    int2 last = int2(width, height) - 1;
    int2 p = int2(fragCoord.xy) * 2;
    return (source.Load(int3(min(p, last), 0)) + source.Load(int3(min(p + int2(1, 0), last), 0))
        + source.Load(int3(min(p + int2(0, 1), last), 0)) + source.Load(int3(min(p + int2(1, 1), last), 0))) * 0.25;
}
