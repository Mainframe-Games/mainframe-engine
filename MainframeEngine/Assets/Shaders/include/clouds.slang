// The cloud field (ADR 0297), shared by every cloud tier and by every directional light's shadow. Its C# mirror is
// CloudField (same hash, same arithmetic: keep them in step; CloudShadowTests compares them). Reads frame.slang's cloud
// rows; with them zero (no clouds, another sky type) cloudsActive() is false and every function returns before its noise.
//   noise:    three octaves of tiling value noise in units of the cloud scale (lattice periods 8, 16, 32), stretched to 0..1
//   density:  saturate((n − (1.1 − 1.2 coverage)) / 0.25), × cloudLayer.w per metre
//   shadow:   follow the light to the layer's middle, T = exp(−density · σ · thickness / max(L.y, 0.05)), × strength
#pragma once

#include "frame.slang"

static const int kCloudPeriod = 8;
static const float kCloudMinLightY = 0.05;
static const float kCloudEdgeWidth = 0.25;
static const float kCloudStretchLow = 0.22;
static const float kCloudStretchHigh = 0.78;

bool cloudsActive()
{
    return frame.cloudLayer.z > 0.0 && frame.cloudLayer.w > 0.0;
}

uint cloudHash(uint v)
{
    uint s = v * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}

float cloudLattice(int x, int y, int period, uint seed)
{
    x = ((x % period) + period) % period;
    y = ((y % period) + period) % period;
    uint h = cloudHash(uint(x) + cloudHash(uint(y) ^ seed));
    return float(h & 0xffffu) / 65535.0;
}

float cloudValueNoise(float2 p, int period, uint seed)
{
    float2 f = floor(p);
    int x = int(f.x);
    int y = int(f.y);
    float2 t = p - f;
    t = t * t * (3.0 - 2.0 * t);
    float a = cloudLattice(x, y, period, seed);
    float b = cloudLattice(x + 1, y, period, seed);
    float c = cloudLattice(x, y + 1, period, seed);
    float d = cloudLattice(x + 1, y + 1, period, seed);
    float bottom = a + (b - a) * t.x;
    float top = c + (d - c) * t.x;
    return bottom + (top - bottom) * t.y;
}

// The stretched FBM (0..1) at p, in units of the cloud scale.
float cloudNoise(float2 p)
{
    float n = 0.5 * cloudValueNoise(p, kCloudPeriod, 0x9e3779b9u)
            + 0.25 * cloudValueNoise(p * 2.0, kCloudPeriod * 2, 0x85ebca6bu)
            + 0.125 * cloudValueNoise(p * 4.0, kCloudPeriod * 4, 0xc2b2ae35u);
    float s = saturate((n / 0.875 - kCloudStretchLow) / (kCloudStretchHigh - kCloudStretchLow));
    return s * s * (3.0 - 2.0 * s);
}

// The relative density (0..1) of noise value n at the layer's coverage.
float cloudCoverage(float n)
{
    return saturate((n - (1.1 - 1.2 * frame.cloudLayer.z)) / kCloudEdgeWidth);
}

// The layer's relative density (0..1) above world xz. Call only while cloudsActive().
float cloudDensity(float2 xz)
{
    return cloudCoverage(cloudNoise((xz - frame.cloudField.xy) * frame.cloudField.z));
}

// The clouds' shadow (1 = lit) at world point p for a directional light shining from L (unit vector towards the light):
// its own factor on the light, applied with or without shadow maps (ADR 0297).
float cloudShadow(float3 p, float3 L)
{
    if (!cloudsActive() || frame.cloudField.w <= 0.0)
        return 1.0;
    float thickness = max(frame.cloudLayer.y, 1.0);
    float top = frame.cloudLayer.x + thickness;
    if (p.y >= top)
        return 1.0;
    float mid = frame.cloudLayer.x + 0.5 * thickness;
    float ly = max(L.y, kCloudMinLightY);
    float2 xz = p.xz + L.xz * ((mid - p.y) / ly);
    float transmittance = exp(-cloudDensity(xz) * frame.cloudLayer.w * thickness / ly);
    float fade = saturate((top - p.y) / thickness);
    return 1.0 + (transmittance - 1.0) * (frame.cloudField.w * fade);
}

// Henyey–Greenstein phase (per steradian).
float cloudHg(float g, float cosTheta)
{
    float g2 = g * g;
    float d = 1.0 + g2 - 2.0 * g * cosTheta;
    return (1.0 - g2) / (4.0 * PI * d * sqrt(d));
}

// Two lobes: a bright forward lobe (the silver lining towards the sun) and a weak back lobe.
float cloudPhase(float cosTheta)
{
    return lerp(cloudHg(-0.25, cosTheta), cloudHg(0.6, cosTheta), 0.7);
}

// Light scattered towards the viewer by cloud at `p` (world), seen along `viewDir`, from one directional light of
// illuminance `illuminance` towards `L`, through an optical depth `towardsLight` of cloud between p and the light:
// single scattering (phase × Beer) plus a multiple-scattering term (Wrenninge's octaves folded into one: a twentieth of
// the extinction, isotropic, brighter), so a thick cloud's shaded side stays light grey, not black.
float3 cloudLightFrom(float3 illuminance, float3 L, float3 viewDir, float towardsLight)
{
    if (all(illuminance <= float3(0.0)))
        return float3(0.0);
    float single = cloudPhase(dot(viewDir, L)) * exp(-towardsLight);
    float multiple = 0.35 * exp(-0.05 * towardsLight);
    return illuminance * (single + multiple) * smoothstep(-0.05, 0.05, L.y); // the planet hides a light below the horizon
}

// A low light reaches a cloud through its sides, not the whole layer: the lighting's path is clamped at this elevation
// (sine), not kCloudMinLightY, so clouds at sunset glow instead of turning black.
static const float kCloudLightMinY = 0.25;

// The optical depth from a point in the layer's middle at xz to the top of the layer towards L (one tap of the field
// half a thickness along the light, averaged with the point's own density).
float cloudOpticalDepthTowards(float2 xz, float density, float3 L)
{
    float half = 0.5 * max(frame.cloudLayer.y, 1.0);
    float ly = max(L.y, kCloudLightMinY);
    float ahead = cloudDensity(xz + L.xz * (half / ly));
    return 0.5 * (density + ahead) * frame.cloudLayer.w * half / ly;
}
