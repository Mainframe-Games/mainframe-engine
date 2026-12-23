// Hex-tiling (Mikkelsen 2022, "Practical Real-Time Hex-Tiling", JCGT 11(2); written from the paper), shared by the
// terrain splat (TerrainSplat.vk.frag) and the water's ripple layers (include/water.slang, WaterMaterial3D.AntiTiling):
// the UV plane is covered by a triangle grid; each of the three vertices around a point carries a random rotation and
// offset of the texture, and the three lookups are blended with barycentric weights sharpened by a power (and by the
// samples' luminance, for colour), so seams vanish while the texture keeps its contrast. The caller fetches the three
// lookups (with gradients rotated by hexRotate) and rotates normals back with hexUnrotate.
#pragma once

#include "common.slang"

uint pcgHash(uint v)
{
    uint state = v * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float3 hash3(int2 p)
{
    uint a = pcgHash(uint(p.x) + pcgHash(uint(p.y)));
    uint b = pcgHash(a);
    uint c = pcgHash(b);
    return float3(float(a), float(b), float(c)) * (1.0 / 4294967296.0);
}

float2 rotate2(float2 v, float s, float c)
{
    return float2(c * v.x - s * v.y, s * v.x + c * v.y);
}

// The three lookups around a point: their UVs, each one's rotation (sin, cos) and the barycentric weights.
struct HexTiling
{
    float2 uv[3];
    float2 rotation[3];
    float3 w;
};

// Skews into a grid of equilateral triangles.
float2 hexSkew(float2 st)
{
    return float2(st.x - 0.57735027 * st.y, 1.15470054 * st.y);
}

//   uv:       relative to the render origin (render-origin.md)
//   origin:   the render origin's own UV: only the hashes need its whole part
//   fraction: the same modulo 1, exactly (renderOriginTurns), for the textures
HexTiling hexTiling(float2 uv, float2 origin, float2 fraction)
{
    const float kScale = 3.4641016; // 2√3: hex cells about a third of a texture repeat
    float2 originCell = hexSkew(origin * kScale);
    float2 originBase = floor(originCell);
    float2 originPart = originCell - originBase;
    float2 skewed = hexSkew(uv * kScale) + originPart;
    int2 base = int2(floor(skewed));
    float3 t = float3(frac(skewed), 0.0);
    t.z = 1.0 - t.x - t.y;
    float s = t.z < 0.0 ? 1.0 : 0.0;
    float s2 = 2.0 * s - 1.0;
    HexTiling h;
    h.w = float3(-t.z * s2, s - t.y * s2, s - t.x * s2);
    int2 v[3] = { base + int2(int(s), int(s)), base + int2(int(s), 1 - int(s)), base + int2(1 - int(s), int(s)) };
    for (int k = 0; k < 3; k++)
    {
        float3 r = hash3(v[k] + int2(originBase));
        float angle = (r.z - 0.5) * 2.0 * PI;
        float sn = sin(angle);
        float cs = cos(angle);
        // The vertex's centre back in UV space (inverse skew, then unscale).
        float2 corner = float2(v[k]) - originPart;
        float2 centre = float2(corner.x + 0.5 * corner.y, corner.y * 0.8660254) / kScale;
        h.uv[k] = rotate2(uv - centre, sn, cs) + centre + fraction + r.xy;
        h.rotation[k] = float2(sn, cs);
    }
    return h;
}

// A gradient (or any UV-frame vector) into lookup k's rotated frame.
float2 hexRotate(HexTiling h, int k, float2 v)
{
    return rotate2(v, h.rotation[k].x, h.rotation[k].y);
}

// A tangent-space normal's xy from lookup k's frame back into the unrotated UV frame.
float2 hexUnrotate(HexTiling h, int k, float2 n)
{
    return rotate2(n, -h.rotation[k].x, h.rotation[k].y);
}

// The blend weights: the barycentric weights sharpened (power 7), favouring the brighter sample (contrast 0.6, as the
// paper does; pass float3(1) for data without a luminance), normalised.
float3 hexWeights(HexTiling h, float3 luminance)
{
    float3 weights = lerp(float3(1.0), luminance, 0.6) * pow(max(h.w, float3(0.0)), float3(7.0));
    return weights / max(weights.x + weights.y + weights.z, 1e-6);
}
