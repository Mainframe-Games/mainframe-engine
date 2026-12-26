// WaterMaterial3D's open-ocean waves (G8c.10/G8c.11, ADR 0298): a sum of 12 Gerstner waves (Finch, GPU Gems 1 ch. 1)
// following the world's wind, for the normals (Water.vk.frag, WaterScene.vk.frag) and the displacement (Water.vk.vert).
// OceanWaves.cs is the CPU replica the water queries use: its tables are these (OceanWavesTests parses this file).
//
// Wave i: wavelength λᵢ = WaveLength × kOceanLengthRatio[i] (0.72ⁱ), direction = the wind's XZ direction turned by
// WaveSpread / 2 × kOceanDirection[i], deep-water dispersion ω = √(g k) rounded to a whole number of turns per hour (the
// shader clock wraps at 3600 s), amplitude aᵢ = Hs × kOceanAmplitude × ratioᵢ (the same steepness kᵢaᵢ for every wave;
// 4 × the height's standard deviation = Hs), Finch's Qᵢ = choppiness / (12 kᵢaᵢ) so crests sharpen but never loop.
// The water parameters (WaveHeight, …) are in the material block's foliage slots (MaterialParams.From(WaterMaterial3D)).
#pragma once

#include "frame.slang"
#include "material.slang"

static const int kOceanWaves = 12;
static const float kOceanLengthRatio[12] = { 1.0, 0.72, 0.5184, 0.373248, 0.26873856, 0.19349176, 0.13931407, 0.10030613, 0.07222041, 0.0519987, 0.03743906, 0.02695612 };
static const float kOceanDirection[12] = { 0.0, -0.62, 0.55, -0.21, 0.83, -0.94, 0.33, -0.47, 0.71, -0.08, 0.96, -0.77 };
static const float kOceanPhase[12] = { 0.0, 2.41, 4.87, 1.13, 3.62, 5.71, 0.58, 2.96, 4.25, 1.79, 5.18, 3.3 };
static const float kOceanAmplitude = 0.24541; // 1 / (4 √(Σ ratioᵢ² / 2))
static const float kOceanGravity = 9.81;
static const float kOceanClockPeriod = 3600.0; // Engine's shader clock wraps here (SceneTree.ShaderTime)

// The ocean parameters inside the material block (zero for every other material, and for water without them).
float waterWaveHeight() { return material.foliage0.x; }      // significant height Hs (m); 0 = no waves
float waterWaveLength() { return material.foliage0.y; }      // the longest wave (m)
float waterWaveChoppiness() { return material.foliage0.z; }  // 0..1
float waterWaveSpread() { return material.foliage0.w; }      // radians
float waterWindResponse() { return material.foliage1.x; }    // 0: wind sets the direction only; 1: height × wind strength
float waterMacroVariation() { return material.foliage1.y; }  // ± fraction
bool  waterAntiTiling() { return material.foliage1.z > 0.5; }
bool  waterWaveDisplacement() { return material.foliage1.w > 0.5; }
float waterSurfDepth() { return material.foliage2.x; }       // column (m) under which surf bands run; 0 = none
float waterSurfPeriod() { return material.foliage2.y; }      // s, a whole divisor of the clock's hour; 0 = the longest wave's
float waterSurfBands() { return material.foliage2.z; }
bool  waterRibbonEdgeFoam() { return material.foliage2.w < 0.5; }

// Any open-ocean feature on: the ocean paths run, otherwise the shaders take exactly their pre-ocean paths.
bool waterOcean()
{
    return waterWaveHeight() > 0.0 || waterAntiTiling() || waterMacroVariation() > 0.0 || waterSurfDepth() > 0.0;
}

// Smooth value noise in 0..1 (hides the common pulse of the two flow phases; the ocean's macro variation).
float waterHash(float2 p)
{
    float3 p3 = frac(float3(p.x, p.y, p.x) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float waterNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = waterHash(i);
    float b = waterHash(i + float2(1.0, 0.0));
    float c = waterHash(i + float2(0.0, 1.0));
    float d = waterHash(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// Layers of waterNoise from 0 to 1, each finer and turned against the one before: noise on one grid shows its straight lines.
float waterRough(float2 p)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6); // twice as fine, by 37 degrees
    float2 q = mul(turn, p) + 17.3;
    float2 r = mul(turn, q) + 17.3;
    return 0.57 * waterNoise(p) + 0.29 * waterNoise(q) + 0.14 * waterNoise(r);
}

// The macro variation at a point, −1..1: x for the ripples (340 m), y for the waves (1.9 km). Neither period is a
// multiple of any layer's repeat.
float2 oceanMacro(float2 xz)
{
    xz = originToWorldXZ(xz);
    return float2(waterNoise(xz * (1.0 / 340.0)), waterNoise(xz * (1.0 / 1900.0) + float2(17.3, 5.9))) * 2.0 - 1.0;
}

// The wind's XZ direction (+X while the wind is calm or vertical).
float2 oceanWindDirection()
{
    float2 w = frame.wind.xz;
    float l = length(w);
    return l > 1e-4 ? w / l : float2(1.0, 0.0);
}

// The significant height at a point: WaveHeight × the wind response × the macro variation.
float oceanHeight(float2 xz)
{
    float h = waterWaveHeight() * lerp(1.0, frame.wind.w, waterWindResponse());
    float mv = waterMacroVariation();
    if (mv > 0.0)
        h *= 1.0 + mv * oceanMacro(xz).y;
    return max(h, 0.0);
}

// Angular speed of a wave of wavenumber k, in whole turns per clock period.
float oceanTurns(float k)
{
    return max(round(sqrt(kOceanGravity * k) * (kOceanClockPeriod / (2.0 * PI))), 1.0);
}

struct OceanSum
{
    float3 offset;   // displacement from the rest position (m)
    float3 normal;   // the displaced surface's normal (world, normalised)
    float  variance; // slope variance of the waves the filter dropped (for the roughness)
};

// The 12-wave Gerstner sum at rest position x0 (XZ relative to the render origin) and clock `time`. Each wave is weighted by
// smoothstep(lo, hi, λ) × smoothstep(gridLo, gridHi, λ): the fragment stage passes 2 and 4 pixel footprints, the vertex
// stage 4 and 8 footprints and 2 and 4 grid cells, so waves the pixel or the grid cannot hold fade out.
OceanSum oceanWaves(float2 x0, float time, float lo, float hi, float gridLo, float gridHi)
{
    OceanSum o;
    o.offset = float3(0.0);
    o.variance = 0.0;
    float h = oceanHeight(x0);
    float L = max(waterWaveLength(), 0.01);
    float s = 2.0 * PI * kOceanAmplitude * h / L; // kᵢaᵢ, the same for every wave
    float q = waterWaveChoppiness() / (12.0 * max(s, 0.01));
    float2 wind = oceanWindDirection();
    float windAngle = atan2(wind.y, wind.x);
    float spread = 0.5 * waterWaveSpread();
    float cycle = time * (1.0 / kOceanClockPeriod);
    float3 slope = float3(0.0); // −∂/∂x, −Σ Q k a sin, −∂/∂z
    for (int i = 0; i < kOceanWaves; i++)
    {
        float lambda = L * kOceanLengthRatio[i];
        if (lambda <= lo || lambda <= gridLo)
        {
            // The waves run longest first: this one and every shorter one are filtered out, all their slope lost.
            o.variance += float(kOceanWaves - i) * s * s * 0.5;
            break;
        }
        float k = 2.0 * PI / lambda;
        float w = smoothstep(lo, hi, lambda) * smoothstep(gridLo, gridHi, lambda);
        float angle = windAngle + spread * kOceanDirection[i];
        float2 d = float2(cos(angle), sin(angle));
        float theta = k * dot(d, x0) + 2.0 * PI * (renderOriginTurns(d / lambda) - frac(oceanTurns(k) * cycle)) + kOceanPhase[i];
        float sn = sin(theta);
        float cs = cos(theta);
        float a = s / k * w;
        float ka = s * w;
        o.offset += float3(q * a * d.x * cs, a * sn, q * a * d.y * cs);
        slope += float3(d.x * ka * cs, q * ka * sn, d.y * ka * cs);
        o.variance += (1.0 - w * w) * s * s * 0.5;
    }
    o.normal = normalize(float3(-slope.x, 1.0 - slope.y, -slope.z));
    return o;
}

// The surf bands' period: the material's, or the longest wave's (rounded to whole turns per clock period).
float oceanSurfPeriod()
{
    float p = waterSurfPeriod();
    return p > 0.0 ? p : kOceanClockPeriod / oceanTurns(2.0 * PI / max(waterWaveLength(), 0.01));
}
