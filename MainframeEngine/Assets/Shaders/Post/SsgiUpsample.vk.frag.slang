// Screen-space global illumination, pass 4 (ADR 0444): writes the two-layer image the lit shaders read at set 0 binding 5
// (include/ambient_occlusion.slang). Layer 0 is the occlusion image as SSAO and the contact shadows left it (white without
// them); layer 1 the light at full resolution: rgb bilinear x depth similarity from the half-resolution texels (the
// closest in depth when none matches), a the view depth it belongs to.
#include "ssgi.slang"

[[vk::binding(0, 1)]] Sampler2D light;             // half resolution: rgb = light, a = linear depth
[[vk::binding(0, 2)]] Sampler2D<float> sceneDepth; // full resolution
[[vk::binding(0, 3)]] Sampler2DArray occlusion;    // what binding 5 would be without this effect

struct Output
{
    float4 occlusion : SV_Target0;
    float4 light : SV_Target1;
};

[shader("fragment")]
Output main(float4 fragCoord : SV_Position)
{
    int2 p = int2(fragCoord.xy);
    uint aw, ah, layers, levels;
    occlusion.GetDimensions(0u, aw, ah, layers, levels);
    Output o;
    o.occlusion = occlusion.Load(int4(min(p, int2(int(aw), int(ah)) - 1), 0, 0));
    o.light = float4(0.0);
    float depth = sceneDepth.Load(int3(p, 0));
    if (isSky(depth))
        return o;

    uint w, h;
    light.GetDimensions(0u, w, h, levels);
    int2 last = int2(int(w), int(h)) - 1;
    float z = -ssgiViewPosition(p, depth).z;
    float invTolerance = 1.0 / (ssgi.filter.y * z);
    float2 f = float2(p & 1) * 0.5;
    float3 sum = float3(0.0), closestLight = float3(0.0);
    float weights = 0.0, closest = 3.0e38;
    [unroll]
    for (int c = 0; c < 4; c++)
    {
        int2 corner = int2(c & 1, c >> 1);
        float bilinear = (corner.x == 1 ? f.x : 1.0 - f.x) * (corner.y == 1 ? f.y : 1.0 - f.y);
        if (bilinear <= 0.0)
            continue;
        float4 s = light.Load(int3(min((p >> 1) + corner, last), 0));
        float difference = abs(s.a - z);
        float r = difference * invTolerance;
        float weight = bilinear * exp2(-r * r);
        sum += s.rgb * weight;
        weights += weight;
        if (difference < closest)
        {
            closest = difference;
            closestLight = s.rgb;
        }
    }

    o.light = float4(weights > 1e-3 ? sum / weights : closestLight, z);
    return o;
}
