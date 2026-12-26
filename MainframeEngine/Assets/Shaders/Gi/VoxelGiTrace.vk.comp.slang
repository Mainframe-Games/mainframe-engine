// Voxel global illumination, 3 of 4 (docs/rendering/voxel-gi.md): every giPush.stride-th probe sends rays through the voxels and
// blends what they bring into what it has.
#include "../include/voxel_gi.slang"

static const int kRays = 48;

float3 turn(float3 v, float4 q) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

float hash(uint n)
{
    n = (n ^ 61u) ^ (n >> 16u);
    n *= 9u;
    n ^= n >> 4u;
    n *= 0x27d4eb2du;
    n ^= n >> 15u;
    return float(n & 0xFFFFFFu) / 16777216.0;
}

[shader("compute")]
[numthreads(8, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint index = id.x * giPush.stride + giPush.first;
    if (index >= kGiCascadeProbes * kGiCascades)
        return;
    uint cascade = index / kGiCascadeProbes;
    int i = int(index % kGiCascadeProbes);
    int3 probe = int3(i % kGiProbes, (i / kGiProbes) % kGiLayers, i / (kGiProbes * kGiLayers));
    uint at = giProbeAt(cascade, probe);
    uint key = giProbeKey(cascade, probe);
    float3 p = giProbePosition(cascade, probe);

    // A random rotation, another for every probe and frame.
    uint seed = key + giScene[0].frame.x * 7919u;
    float u = hash(seed);
    float2 a = float2(hash(seed + 1u), hash(seed + 2u)) * 2.0 * kGiPi;
    float4 q = float4(sqrt(1.0 - u) * sin(a.x), sqrt(1.0 - u) * cos(a.x), sqrt(u) * sin(a.y), sqrt(u) * cos(a.y));

    float4 sky = float4(0.0);
    float4 red = float4(0.0);
    float4 green = float4(0.0);
    float4 blue = float4(0.0);
    int behind = 0;
    uint finest = cascade; // a coarse probe stands for more
    float start = giScene[0].level[finest].w;
    for (int r = 0; r < kRays; r++)
    {
        float y = 1.0 - (float(r) + 0.5) * 2.0 / float(kRays);
        float ring = sqrt(max(1.0 - y * y, 0.0));
        float phi = float(r) * 2.39996323;
        float3 d = turn(float3(cos(phi) * ring, y, sin(phi) * ring), q);
        GiRay ray = giTrace(p, d, start * 0.5, 0.12, finest);
        behind += ray.behind ? 1 : 0;
        float4 basis = float4(kGiY0, kGiY1 * d);
        sky += basis * ray.through;
        red += basis * ray.light.r;
        green += basis * ray.light.g;
        blue += basis * ray.light.b;
    }

    float weight = 4.0 * kGiPi / float(kRays);
    GiProbe old = giProbes[at];
    uint age = old.key == key && giScene[0].frame.y == 0u ? old.age & ~kGiInside : 0u;
    float take = max(1.0 / float(age + 1u), 0.06);
    GiProbe next;
    next.sky = giPackHalves(age == 0u ? sky * weight : lerp(giHalves(old.sky), sky * weight, take));
    next.red = giPackHalves(age == 0u ? red * weight : lerp(giHalves(old.red), red * weight, take));
    next.green = giPackHalves(age == 0u ? green * weight : lerp(giHalves(old.green), green * weight, take));
    next.blue = giPackHalves(age == 0u ? blue * weight : lerp(giHalves(old.blue), blue * weight, take));
    next.key = key;
    next.age = min(age + 1u, 1000u) | (behind * 2 > kRays ? kGiInside : 0u);
    giProbes[at] = next;
}
