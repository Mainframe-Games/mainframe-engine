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
#include "sky.slang"
#include "atmosphere.slang"

[[vk::binding(0, 1)]] Sampler2D skyViewLut;

// Stars: an octahedral grid of kStarCells² direction cells in the star frame, one star in about 3 % of cells, placed
// and sized by a hash of the cell. A star is a Gaussian at least half a pixel wide whose total brightness stays the same
// as it widens, so stars neither shimmer nor drop out as the camera turns or zooms out (no screen-space derivatives).
static const float kStarCells = 2048.0;
static const float kStarCellAngle = 3.5449 / kStarCells; // sqrt(4π) / cells: a cell's mean angular size (rad)
static const float kStarRadius = 0.12;                   // in cells, before the pixel-size floor
static const float kStarFade = 1e5;                      // stars fade out as the sky's luminance per unit sun rises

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

float3 stars(float3 dir, float pixelAngle)
{
    // Into the star frame: the inverse (conjugate) of StarsRotation.
    float3 q = -float3(sky.skyColor.w, sky.horizonColor.w, sky.sunDirection.w);
    float3 d = dir + 2.0 * cross(q, cross(q, dir) + sky.sun.y * dir);
    float2 cell = octahedral(d) * kStarCells;
    uint2 id = uint2(min(cell, kStarCells - 1.0));
    uint h = pcgHash(id.x + pcgHash(id.y));
    if ((h & 0xffffu) >= 1966u) // 3 % of cells
        return float3(0.0);
    uint h1 = pcgHash(h);
    uint h2 = pcgHash(h1);
    float2 centre = 0.3 + 0.4 * float2(hashUnit(h1), hashUnit(h1 >> 16u)); // inside the cell, clear of its edges
    float2 offset = cell - float2(id) - centre;
    float radius = clamp(0.5 * pixelAngle / kStarCellAngle, kStarRadius, 0.3);
    float b = hashUnit(h2);
    float brightness = b * b * b * (kStarRadius * kStarRadius) / (radius * radius);
    float3 tint = lerp(float3(1.0, 0.85, 0.7), float3(0.75, 0.85, 1.0), hashUnit(h2 >> 16u));
    return tint * brightness * exp(-dot(offset, offset) / (radius * radius));
}

// The sun disc's edge, for any disc: cos of its angular radius, the direction towards it.
float discMask(float3 dir, float3 towards, float cosRadius)
{
    float softEdge = max(1.0 - cosRadius, 0.0001);
    return smoothstep(cosRadius - softEdge * 0.05, cosRadius, dot(dir, towards));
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

    // The discs and stars, hidden by the planet and left out of captures.
    if (sky.sun.z < 0.5 && raySphere(float3(0.0, viewR, 0.0), dir, bottom) < 0.0)
    {
        float moonMask = sky.groundColor.w > 0.5 ? discMask(dir, sky.moon.xyz, sky.moon.w) : 0.0;
        if (sky.night.a > 0.0)
        {
            // The LUT is per unit of sun illuminance, so the fade does not depend on the sun's energy.
            float fade = saturate(1.0 - dot(lut, float3(0.2126, 0.7152, 0.0722)) * PI * kStarFade);
            float rayScale = sky.sun.w > 0.0 ? sky.sun.w : 1.0;
            float pixelAngle = 2.0 * rayScale / (frame.projection[1][1] * frame.viewport.y);
            if (fade > 0.0)
                color += stars(dir, pixelAngle) * (sky.night.a * fade * (1.0 - moonMask));
        }
        color += sky.groundColor.rgb * moonMask;
        color += sky.sunColorIntensity.rgb * discMask(dir, sunDir, sky.sun.x);
    }

    return float4(applySkyFog(color, dir), 1.0);
}
