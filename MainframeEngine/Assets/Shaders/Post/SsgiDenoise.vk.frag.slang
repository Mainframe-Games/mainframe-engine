// Screen-space global illumination, passes 2 and 3 (ADR 0444): a 4 x 4 depth-aware blur of the half-resolution light. The
// first pass takes neighbouring texels (offsets -1..2: each of the pattern's 16 rotations once), the second texels 4
// apart (-6, -2, 2, 6), so the two cover 16 x 16 texels. A tap weighs less the further it is from the centre's depth plane.
#include "ssgi.slang"

[[vk::binding(0, 1)]] Sampler2D source; // rgb = light, a = linear depth

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    uint w, h, levels;
    source.GetDimensions(0u, w, h, levels);
    int2 last = int2(int(w), int(h)) - 1;
    int2 p = int2(fragCoord.xy);
    float4 centre = source.Load(int3(p, 0));
    float z = centre.a;
    if (z >= kSsgiSky * 0.5)
        return centre;

    float zl = source.Load(int3(max(p - int2(1, 0), int2(0)), 0)).a;
    float zr = source.Load(int3(min(p + int2(1, 0), last), 0)).a;
    float zu = source.Load(int3(max(p - int2(0, 1), int2(0)), 0)).a;
    float zd = source.Load(int3(min(p + int2(0, 1), last), 0)).a;
    bool useLeft = p.x >= last.x || (p.x > 0 && abs(z - zl) < abs(zr - z));
    bool useUp = p.y >= last.y || (p.y > 0 && abs(z - zu) < abs(zd - z));
    float2 gradient = float2(useLeft ? z - zl : zr - z, useUp ? z - zu : zd - z);
    float invTolerance = 1.0 / (ssgi.filter.x * z);

    float spacing = ssgi.filter.z;
    float3 sum = float3(0.0);
    float weights = 0.0;
    for (int j = 0; j < 4; j++)
    {
        for (int i = 0; i < 4; i++)
        {
            int2 offset = spacing > 1.0 ? int2((float2(int2(i, j)) - 1.5) * spacing) : int2(i, j) - 1;
            int2 tap = clamp(p + offset, int2(0), last);
            float4 s = source.Load(int3(tap, 0));
            float r = (s.a - (z + dot(gradient, float2(tap - p)))) * invTolerance;
            float weight = exp2(-r * r) + (all(tap == p) ? 1e-4 : 0.0);
            sum += s.rgb * weight;
            weights += weight;
        }
    }

    return float4(weights > 1e-4 ? sum / weights : centre.rgb, z);
}
