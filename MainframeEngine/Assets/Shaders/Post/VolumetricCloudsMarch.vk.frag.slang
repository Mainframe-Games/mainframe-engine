// Volumetric clouds (ADR 0297, phase 2), pass 1 of 3: the ray march at quarter resolution. The cloud shell lies between
// two spheres about the planet's centre (straight below the camera), at the layer's base and top: the view ray crosses it
// from a camera below, inside or above it, and ends at the scene's surface (or the ground, or pc.ray.w). The ray goes
// through a point of the texel's 4 × 4 footprint that moves every frame (unjittered by TAA); pc.ray.x steps through it,
// offset by interleaved gradient noise that turns each frame: the temporal pass accumulates both. Per step: the
// baked cloud field (clouds.slang's, one tap) × a height profile (a quick rise from the base, rounded tops as high as
// the field is above the coverage threshold) eroded by a 32³ detail noise; lit by the sun and the moon through kLightTaps taps of the profile towards them
// (clouds.slang's cloudLightFrom, as the Layer tier lights its sheet) and by the sky's ambient light (brighter at the
// top), integrated as Hillaire (2015) does with albedo 1. The result fades with the clouds' mean distance (as the Layer
// tier's sheet does) and takes the analytic fog's aerial perspective there. Writes rgb = in-scatter, a = transmittance.
// Set 0 is the view's frame set (camera, the cloud rows, sky lighting).
#include "volumetric_fog.slang"
#include "environment.slang"
#include "clouds.slang"
#include "cloud_samples.slang"
#include "fog.slang"

[[vk::binding(0, 1)]] Sampler2D<float> sceneDepth;  // point
[[vk::binding(1, 1)]] Sampler3D detailVolume;       // 32³, tiling, trilinear

struct March
{
    float4 ray;    // x = steps, y = noise frame, z = the planet's radius (m), w = the farthest reach (m)
    float4 detail; // x = 1 / detail period (1/m), y = detail strength, z = scene pixels per texel
    float4 sizes;  // xy = this target's size, zw = the scene's (pixels)
};

[[vk::push_constant]] ConstantBuffer<March> pc;

static const int kLightTaps = 4;
static const float kLightReach[kLightTaps] = { 0.06, 0.18, 0.4, 0.75 }; // of the thickness, along the light
static const float kFadeDistance = 30000.0; // m: as the Layer tier's sheet (Sky.Physical's kCloudFadeDistance)

float interleavedNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// The field's noise value (0..1) at world xz: clouds.slang's, from the baked texture.
float fieldNoise(float2 xz)
{
    return cloudFieldAt((xz - frame.cloudField.xy) * frame.cloudField.z);
}

// The coverage threshold: the noise value where the Layer tier's density starts (clouds.slang's cloudCoverage).
float coverageThreshold()
{
    return 1.1 - 1.2 * frame.cloudLayer.z;
}

// The shape (0..1) at relative height h (0 at the base, 1 at the top) above a point of noise value n: a dome. The height
// signal runs from 0 where the cloud starts (n at the threshold) to 1 at the field's peak, over the whole range above
// the threshold (not the Layer tier's narrow edge, which saturates in the cores), and the cloud stands where it exceeds
// h²: tops at √signal, rounded and of every height, sides steep at the base, never a flat lid at the layer's top
// (issue #297: a saturated density with a linear threshold drew flat-topped, straight-sided blocks).
float profile(float h, float n)
{
    float t = coverageThreshold();
    float signal = (n - t) / max(1.0 - t, kCloudEdgeWidth);
    return saturate(h * 10.0) * saturate((signal - h * h) * 4.0);
}

// The cloud's relative density at a point: the profile eroded by the detail noise.
float densityAt(float3 p, float h)
{
    float n = fieldNoise(p.xz);
    if (n <= coverageThreshold())
        return 0.0;
    float shape = profile(h, n);
    if (shape <= 0.0)
        return 0.0;
    float erosion = pc.detail.y * detailVolume.SampleLevel(float3(p.x - frame.cloudField.x, p.y, p.z - frame.cloudField.y) * pc.detail.x, 0.0).r;
    return saturate((shape - erosion) / max(1.0 - erosion, 1e-3));
}

// The optical depth from a point at relative height h towards a light L (unit, towards it): kLightTaps taps of the
// profile, without the detail.
float opticalDepthTowards(float3 p, float h, float3 L, float thickness, float sigma)
{
    float ly = max(L.y, kCloudLightMinY);
    float depth = 0.0;
    float previous = 0.0;
    for (int i = 0; i < kLightTaps; i++)
    {
        float s = kLightReach[i] * thickness / ly;
        float3 q = p + L * s;
        float hq = h + (s * L.y) / thickness;
        if (hq > 1.0)
            break;
        depth += profile(hq, fieldNoise(q.xz)) * (s - previous);
        previous = s;
    }
    return depth * sigma;
}

// The ray's distance to a sphere of height `height` above the ground, from a camera at height y (both m) on a planet of
// radius R, with the ray's cosine to the zenith mu: the roots written so the large radius does not cancel. `k` is
// (R + height)² − (R + y)²: positive with the camera inside the sphere. Returns the far root inside, the near one outside
// (or −1 when the ray misses it).
float shellExit(float a, float mu, float k)
{
    float q = sqrt(max(a * a * mu * mu + k, 0.0));
    return mu >= 0.0 ? k / (q + a * mu) : q - a * mu;
}

float shellEnter(float a, float mu, float k)
{
    float disc = a * a * mu * mu + k;
    if (mu >= 0.0 || disc < 0.0)
        return -1.0;
    return -k / (sqrt(disc) - a * mu); // the near root: −k / the far one
}

float shellFarFromOutside(float a, float mu, float k)
{
    return sqrt(max(a * a * mu * mu + k, 0.0)) - a * mu;
}

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    if (!cloudsActive())
        return float4(0.0, 0.0, 0.0, 1.0);
    float2 sceneSize = pc.sizes.zw;
    float scale = pc.detail.z;
    int2 pixel = volumetricPixel(int2(fragCoord.xy), sceneSize, int(scale));
    float depth = sceneDepth.Load(int3(pixel, 0));
    // The ray goes through a point of the texel's footprint that moves every frame (cloudSubTexel: the temporal pass
    // places each sample at its point in a half-resolution history, so far clouds are filtered, not point-sampled, and
    // edges keep their shape), through the unjittered projection. Each texel's sequence is shifted by its own noise, so a
    // neighbourhood holds the footprint's spread and the temporal pass's clip box keeps the history.
    float2 subTexel = cloudSubTexel(fragCoord.xy, pc.ray.y);
    float3 origin, dir;
    volumetricUnjitteredRay((floor(fragCoord.xy) + subTexel) * scale, sceneSize, origin, dir);
    float reach = pc.ray.w;
    if (!isSky(depth))
        reach = min(reach, length(volumetricWorldPosition(pixel, depth, sceneSize) - origin));

    float R = pc.ray.z;
    float base = frame.cloudLayer.x;
    float thickness = max(frame.cloudLayer.y, 1.0);
    float top = base + thickness;
    float y = origin.y;
    float a = R + y;
    float mu = dir.y;
    float kBase = (base - y) * (2.0 * R + base + y);
    float kTop = (top - y) * (2.0 * R + top + y);
    float kGround = -y * (2.0 * R + y);

    // The ray's stretch inside the shell.
    float enter;
    float exit;
    if (y < base)
    {
        if (y > 0.0 && shellEnter(a, mu, kGround) >= 0.0)
            return float4(0.0, 0.0, 0.0, 1.0); // the ray meets the ground first
        enter = shellExit(a, mu, kBase);
        exit = shellExit(a, mu, kTop);
    }
    else if (y <= top)
    {
        enter = 0.0;
        exit = shellExit(a, mu, kTop);
        float below = shellEnter(a, mu, kBase);
        if (below >= 0.0)
            exit = below;
    }
    else
    {
        enter = shellEnter(a, mu, kTop);
        if (enter < 0.0)
            return float4(0.0, 0.0, 0.0, 1.0);
        float below = shellEnter(a, mu, kBase);
        exit = below >= 0.0 ? below : shellFarFromOutside(a, mu, kTop);
    }
    exit = min(exit, reach);
    if (!(exit > enter))
        return float4(0.0, 0.0, 0.0, 1.0);

    int steps = int(pc.ray.x);
    float ds = (exit - enter) / float(steps);
    float jitter = interleavedNoise(fragCoord.xy + 5.588238 * pc.ray.y);
    float sigma = frame.cloudLayer.w;
    float3 sunE = frame.cloudSun.rgb;
    float3 moonE = frame.cloudMoon.rgb;
    float3 sunL = frame.cloudSunDirection.xyz;
    float3 moonL = frame.cloudMoonDirection.xyz;
    bool sunUp = any(sunE > float3(0.0)) && sunL.y > -0.05;
    bool moonUp = any(moonE > float3(0.0)) && moonL.y > -0.05;
    float3 ambient = iblDiffuse(float3(0.0, 1.0, 0.0));

    float3 scattered = float3(0.0);
    float transmittance = 1.0;
    float depthSum = 0.0;
    float weightSum = 0.0;
    for (int s = 0; s < steps; s++)
    {
        float t = enter + (float(s) + jitter) * ds;
        float3 p = origin + dir * t;
        // The height above the curved ground: (r² − R²) / (r + R), with r² − R² written without the large radius.
        float r2mR2 = y * (2.0 * R + y) + t * (2.0 * a * mu + t);
        float height = r2mR2 / (sqrt(max(a * a + t * (2.0 * a * mu + t), 0.0)) + R);
        float h = saturate((height - base) / thickness);
        float extinction = sigma * densityAt(float3(p.x, height, p.z), h);
        if (extinction <= 0.0)
            continue;

        float3 light = ambient * lerp(0.6, 1.0, h);
        if (sunUp)
            light += cloudLightFrom(sunE, sunL, dir, opticalDepthTowards(p, h, sunL, thickness, sigma));
        if (moonUp)
            light += cloudLightFrom(moonE, moonL, dir, opticalDepthTowards(p, h, moonL, thickness, sigma));
        float stepTransmittance = exp(-extinction * ds);
        float absorbed = transmittance * (1.0 - stepTransmittance);
        scattered += light * absorbed;
        depthSum += t * absorbed;
        weightSum += absorbed;
        transmittance *= stepTransmittance;
        if (transmittance < 0.01)
            break;
    }

    if (weightSum <= 0.0)
        return float4(0.0, 0.0, 0.0, 1.0);

    // The clouds fade into the sky behind them with distance, then take the analytic fog at their mean depth.
    float distance = depthSum / weightSum;
    float fade = exp(-distance / kFadeDistance);
    scattered *= fade;
    float opacity = (1.0 - transmittance) * fade;
    float3 at = origin + dir * distance;
    float3 fogged = applyFog(float3(0.0), at);
    float amount = 1.0 - (applyFog(float3(1.0), at) - fogged).x;
    scattered = scattered * (1.0 - amount) + fogged * opacity;
    return float4(scattered, 1.0 - opacity);
}
