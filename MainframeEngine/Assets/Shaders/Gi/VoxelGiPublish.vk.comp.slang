// Voxel global illumination, 4 of 4 (docs/rendering/voxel-gi.md): the probes go into the texture that lit surfaces sample
// (probes.slang), in the order of their places; the cascades lie behind each other along z. A probe that was not traced
// yet shows the nearest one that was.
#include "../include/voxel_gi.slang"

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= kGiCascadeProbes * kGiCascades)
        return;
    uint cascade = id.x / kGiCascadeProbes;
    int i = int(id.x % kGiCascadeProbes);
    int3 probe = int3(i % kGiProbes, (i / kGiProbes) % kGiLayers, i / (kGiProbes * kGiLayers));
    uint at = giProbeAt(cascade, probe);
    GiProbe it = giProbes[at];
    if (it.key != giProbeKey(cascade, probe) || it.age == 0u)
    {
        int near = giNearestProbe(giProbePosition(cascade, probe));
        if (near >= 0)
        {
            it = giProbes[near];
        }
        else
        {
            it.sky = giPackHalves(float4(2.0 * kGiPi * kGiY0, 0.0, kGiPi * kGiY1, 0.0)); // the upper half of the sphere
            it.red = uint2(0u);
            it.green = uint2(0u);
            it.blue = uint2(0u);
        }
    }
    else if (it.age >= kGiInside)
    {
        // Inside of a wall or under a floor: what is beside it, so that surfaces near it do not take its dark.
        float4 sky = float4(0.0);
        float4 red = float4(0.0);
        float4 green = float4(0.0);
        float4 blue = float4(0.0);
        float found = 0.0;
        for (int n = 0; n < 6; n++)
        {
            int3 beside = probe;
            beside[n >> 1] += (n & 1) == 0 ? 1 : -1;
            if (any(beside < int3(0)) || any(beside >= int3(kGiProbes, kGiLayers, kGiProbes)))
                continue;
            GiProbe other = giProbes[giProbeAt(cascade, beside)];
            if (other.key != giProbeKey(cascade, beside) || other.age == 0u || other.age >= kGiInside)
                continue;
            found += 1.0;
            sky += giHalves(other.sky);
            red += giHalves(other.red);
            green += giHalves(other.green);
            blue += giHalves(other.blue);
        }

        if (found > 0.0)
        {
            it.sky = giPackHalves(sky / found);
            it.red = giPackHalves(red / found);
            it.green = giPackHalves(green / found);
            it.blue = giPackHalves(blue / found);
        }
    }

    int3 texel = probe + int3(0, 0, int(cascade) * kGiProbes);
    giVolume[texel] = giHalves(it.sky);
    giVolume[texel + int3(0, kGiLayers, 0)] = giHalves(it.red);
    giVolume[texel + int3(0, 2 * kGiLayers, 0)] = giHalves(it.green);
    giVolume[texel + int3(0, 3 * kGiLayers, 0)] = giHalves(it.blue);
    float ground = giScene[0].sun.w > 0.5 ? giProbeGround[cascade * uint(kGiProbes * kGiProbes) + uint(probe.z * kGiProbes + probe.x)] : 0.0;
    giVolume[texel + int3(0, 4 * kGiLayers, 0)] = float4(ground, 0.0, 0.0, 0.0);
}
