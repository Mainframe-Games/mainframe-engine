// Physical sky (ADR 0154): the sky-view LUT (Sky/AtmosphereSkyView.vk.frag) looked up in the view direction, scaled
// to the sun's illuminance in the engine's units, plus the sun disc coloured by the atmosphere's transmittance (the C#
// side computes it with AtmosphereModel), plus the night: a uniform glow (in captures too, so the ambient follows it),
// stars and the moon disc (both left out of captures). SkyParams (sky.slang) carries:
//   skyColor.x/y     = view radius, planet radius (km)
//   horizonColor.rgb = sky radiance scale: π × the sun's linear colour × energy × EnergyMultiplier
//   groundColor.rgb  = the moon disc's radiance (linear); groundColor.w = 1 when a moon is drawn
//   sunDirection.xyz = world direction towards the sun
//   sunColorIntensity.rgb = the sun disc's radiance (already transmitted and scaled)
//   sun.x            = cos of the disc's angular radius
//   sun.z            = 1 in an image-based lighting capture (no sun disc, stars or moon disc; ADR 0150)
//   (skyColor.w, horizonColor.w, sunDirection.w, sun.y) = StarsRotation (x, y, z, w): star field to world
//   night.rgb        = the night glow's radiance (linear colour × energy × night factor)
//   night.a          = the stars' energy × night factor
//   moon.xyz         = world direction towards the moon; moon.w = cos of the moon disc's angular radius
// Only skyRay depends on the camera, so the pass draws into any view or cube face.
// Clouds (ADR 0297, the Layer tier): with frame.slang's cloud rows set and the Volumetric tier not drawing them
// (cloudSun.w = 0; captures always draw them), the view ray meets a sphere about the planet's centre at the layer's middle
// height; the cloud there covers the sky behind it and dims the discs and stars (layerClouds below).
#include "sky.slang"
#include "atmosphere.slang"
#include "clouds.slang"

[[vk::binding(0, 1)]] Sampler2D skyViewLut;

// Stars: an octahedral grid of kStarCells² direction cells in the star frame, a star in about 48 % of cells (about
// 126 000 on the sphere), placed and sized by a hash of the cell. A star is a Gaussian measured in true angle from its
// direction (so the grid's smaller cells near its folds do not shrink it), at least 0.75 of a pixel in radius (sigma
// about 0.53 px), with its total brightness kept as it widens: a star's sum over the pixels stays nearly the same
// wherever it falls between them, so stars do not shimmer as the camera turns. The 3x3 neighbour cells are summed (wrapped
// across the octahedral edges), so a star wider than its cell is not cut off. No screen-space derivatives.
static const int kStarCells = 512;
static const uint kStarFill = 31457u;    // of 65536: 48 % of cells hold a star
static const float kStarRadius = 2.1e-4; // rad: the radius before the pixel-size floor (a telephoto view)
// rad: the neighbours reach at least 1.1 of the smallest cells (0.566 × sqrt(4π) / 512 = 3.9e-3 rad), 2.5 radii
static const float kStarMaxRadius = 1.7e-3;
static const float kStarFade = 1e5;      // stars fade out as the sky's luminance per unit sun rises

uint pcgHash(uint v)
{
    uint s = v * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}

float hashUnit(uint h) { return float(h & 0xffffu) / 65535.0; }

float2 octahedral(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 p = n.xz;
    if (n.y < 0.0)
        p = (1.0 - abs(p.yx)) * float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
    return p * 0.5 + 0.5;
}

float3 octahedralDirection(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    float3 n = float3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
    if (n.y < 0.0)
        n.xz = (1.0 - abs(n.zx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.z >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

// A cell index past the grid's edge: the octahedral map mirrors each edge about its midpoint.
int2 wrapStarCell(int2 c)
{
    const int last = kStarCells - 1;
    if (c.x < 0 || c.x > last)
        c = int2(clamp(c.x, 0, last), last - c.y);
    if (c.y < 0 || c.y > last)
        c = int2(last - c.x, clamp(c.y, 0, last));
    return c;
}

float3 stars(float3 dir, float pixelAngle)
{
    // Into the star frame: the inverse (conjugate) of StarsRotation.
    float3 q = -float3(sky.skyColor.w, sky.horizonColor.w, sky.sunDirection.w);
    float3 d = dir + 2.0 * cross(q, cross(q, dir) + sky.sun.y * dir);
    int2 id = min(int2(octahedral(d) * float(kStarCells)), int2(kStarCells - 1));
    float radius = clamp(0.75 * pixelAngle, kStarRadius, kStarMaxRadius);
    float invRadius2 = 1.0 / (radius * radius);
    float3 sum = float3(0.0);
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            int2 c = id + int2(x, y);
            int2 w = wrapStarCell(c);
            if (any(w != c) && all(abs(w - id) <= int2(1))) // wrapped onto a cell this loop already visits
                continue;
            uint h = pcgHash(uint(w.x) + pcgHash(uint(w.y)));
            if ((h & 0xffffu) >= kStarFill)
                continue;
            uint h1 = pcgHash(h);
            uint h2 = pcgHash(h1);
            float2 centre = 0.1 + 0.8 * float2(hashUnit(h1), hashUnit(h1 >> 16u));
            float3 offset = d - octahedralDirection((float2(w) + centre) / float(kStarCells)); // chord ≈ angle
            float b = hashUnit(h2);
            float3 tint = lerp(float3(1.0, 0.85, 0.7), float3(0.75, 0.85, 1.0), hashUnit(h2 >> 16u));
            sum += tint * (b * b * b) * exp(-dot(offset, offset) * invRadius2);
        }
    }
    return sum * (kStarRadius * kStarRadius * invRadius2);
}

// The sun disc's edge, for any disc: cos of its angular radius, the direction towards it.
float discMask(float3 dir, float3 towards, float cosRadius)
{
    float softEdge = max(1.0 - cosRadius, 0.0001);
    return smoothstep(cosRadius - softEdge * 0.05, cosRadius, dot(dir, towards));
}

// Far clouds take the sky's colour in their own direction over this distance (m), so the layer meets the horizon.
static const float kCloudFadeDistance = 30000.0;

// The Layer tier: blends the cloud the view ray `dir` meets into `color` (the sky behind it, before the discs) and
// returns the cloud's transmittance (1 = no cloud). Drawn only from below the layer's middle (from above it would lie
// over the ground's geometry: the Volumetric tier's job).
float layerClouds(inout float3 color, float3 dir, float viewR, float bottom)
{
    if (!cloudsActive() || frame.cloudSun.w > 0.5)
        return 1.0;
    float3 cam = frame.cameraPosition.xyz;
    float thickness = max(frame.cloudLayer.y, 1.0);
    float mid = frame.cloudLayer.x + 0.5 * thickness;
    if (cam.y >= mid)
        return 1.0;

    // The sphere of radius R + mid about the planet's centre (the ground at y = 0), from a camera at R + cam.y: the
    // root written so the large radius does not cancel (k / (sqrt(b) + a·mu) = sqrt(b) − a·mu).
    float R = bottom * 1000.0;
    float a = R + cam.y;
    float mu = dir.y;
    float k = (mid - cam.y) * (2.0 * R + mid + cam.y);
    float t = k / (sqrt(a * a * mu * mu + k) + a * mu);
    float3 hit = cam + dir * t;
    float density = cloudDensity(hit.xz);
    if (density <= 0.0)
        return 1.0;

    float cosHit = saturate((a * mu + t) / (R + mid)); // the ray's slant through the shell at the hit
    float opacity = 1.0 - exp(-density * frame.cloudLayer.w * thickness / max(cosHit, kCloudMinLightY));
    float3 ambient = skyViewLut.SampleLevel(skyViewUv(viewR, bottom, 1.0, 1.0), 0.0).rgb * sky.horizonColor.rgb + sky.night.rgb;
    float3 sunL = frame.cloudSunDirection.xyz;
    float3 moonL = frame.cloudMoonDirection.xyz;
    float3 light = ambient
        + cloudLightFrom(frame.cloudSun.rgb, sunL, dir, cloudOpticalDepthTowards(hit.xz, density, sunL))
        + cloudLightFrom(frame.cloudMoon.rgb, moonL, dir, cloudOpticalDepthTowards(hit.xz, density, moonL));
    light = lerp(color, light, exp(-t / kCloudFadeDistance));
    color = lerp(color, light, opacity);
    return 1.0 - opacity;
}

[shader("fragment")]
float4 main([[vk::location(0)]] float2 inUV) : SV_Target0 // inUV: NDC
{
    float3 dir = skyRay(inUV);
    float viewR = sky.skyColor.x;
    float bottom = sky.skyColor.y;
    float3 sunDir = normalize(sky.sunDirection.xyz);

    // The LUT is parameterized by the azimuth from the sun: the cosine between the horizontal projections.
    float2 viewH = dir.xz;
    float2 sunH = sunDir.xz;
    float cosLightView = dot(viewH, viewH) > 1e-10 && dot(sunH, sunH) > 1e-10 ? dot(normalize(viewH), normalize(sunH)) : 1.0;
    float3 lut = skyViewLut.SampleLevel(skyViewUv(viewR, bottom, dir.y, cosLightView), 0.0).rgb;
    float3 color = lut * sky.horizonColor.rgb + sky.night.rgb; // the night glow also lights through the capture
    // What geometry fog follows (fog.slang fogLight): the sky just above the horizon, never below it.
    float3 fogSky = skyViewLut.SampleLevel(skyViewUv(viewR, bottom, max(dir.y, 0.05), cosLightView), 0.0).rgb *
                    sky.horizonColor.rgb + sky.night.rgb;

    bool aboveHorizon = raySphere(float3(0.0, viewR, 0.0), dir, bottom) < 0.0;
    float cloudT = aboveHorizon ? layerClouds(color, dir, viewR, bottom) : 1.0;

    // The discs and stars, hidden by the planet and the clouds, and left out of captures.
    if (sky.sun.z < 0.5 && aboveHorizon && cloudT > 0.0)
    {
        float moonMask = sky.groundColor.w > 0.5 ? discMask(dir, sky.moon.xyz, sky.moon.w) : 0.0;
        if (sky.night.a > 0.0)
        {
            // The LUT is per unit of sun illuminance, so the fade does not depend on the sun's energy.
            float fade = saturate(1.0 - dot(lut, float3(0.2126, 0.7152, 0.0722)) * PI * kStarFade);
            float rayScale = sky.sun.w > 0.0 ? sky.sun.w : 1.0;
            float pixelAngle = 2.0 * rayScale / abs(frame.projection[1][1] * frame.viewport.y); // the centre pixel, the widest
            if (fade > 0.0)
                color += stars(dir, pixelAngle) * (sky.night.a * fade * (1.0 - moonMask)) * cloudT;
        }
        color += sky.groundColor.rgb * (moonMask * cloudT);
        color += sky.sunColorIntensity.rgb * (discMask(dir, sunDir, sky.sun.x) * cloudT);
    }

    return float4(applySkyFogAerial(color, dir, fogSky), 1.0);
}
