// Distance + height fog (WorldEnvironment's Fog* exports, ADR 0150) from the per-frame data (frame.fogColor,
// frame.fogParams). Density at height y is fogParams.x × exp(−fogParams.z × max(y − fogParams.y, 0)): uniform below the
// fog height, thinning above it (height density 0 = uniform everywhere). The optical depth along the view ray is
// integrated exactly, so it holds wherever the camera is. Sun scatter adds the first directional light's colour to the
// fog when looking towards it (Godot's fog_sun_scatter). fogColor.a is 0 while fog is off, otherwise 1 + the volumetric
// fog's length while that view runs it (ADR 0171; 0 normally): the march covers that stretch of each ray (from the camera,
// or from where the ray drops below frame.fogStartHeight, #310) and this integral the rest, so nothing is counted twice.
#pragma once

#include "frame.slang"
#include "lights_data.slang"

// ∫ density(y) dy from the fog height to y (negative below it).
float fogHeightIntegral(float y, float density, float height, float heightDensity)
{
    float above = y - height;
    if (above <= 0.0 || heightDensity < 1e-5)
        return density * above;
    return density * (1.0 - exp(-heightDensity * above)) / heightDensity;
}

// The fog's own light along the view direction (unit vector from the camera), without the sun scatter: the authored
// colour, towards the sky with aerial perspective. The volumetric march adds it per step (#486).
float3 fogBaseLight(float3 viewDir)
{
    float3 color = frame.fogColor.rgb;
    // Aerial perspective needs the baked radiance cube: a sky, ReflectedLightSource not Disabled (kEnvSkySpecular) and a
    // shader with set 0 binding 2. Otherwise (no sky, reflections off, the sky pass, Text3D) the authored colour stays.
#ifdef MF_RADIANCE_MAP
    if (frame.fogAerial > 0.0 && (environmentFlags() & kEnvSkySpecular) != 0u)
    {
        // Mip 0, the sharp sky just above the horizon: what the sky pass fogs toward (Sky.Physical's fogSky), so far
        // geometry meets the horizon without a seam. A rough mip averages in the dark ground below the horizon.
        float3 sky = radianceMap.SampleLevel(float4(viewDir.x, max(viewDir.y, 0.05), viewDir.z, 0.0), 0.0).rgb;
        color = lerp(color, sky, frame.fogAerial);
    }
#endif
    return color;
}

// The fog's light along the view direction (unit vector from the camera).
float3 fogLight(float3 viewDir)
{
    float3 color = fogBaseLight(viewDir);
    float scatter = frame.fogParams.w;
    if (scatter > 0.0 && lights.counts.x > 0)
    {
        float3 toSun = -normalize(lights.dir[0].directionIntensity.xyz);
        float amount = pow(max(dot(viewDir, toSun), 0.0), 8.0);
        color += lights.dir[0].color.rgb * lights.dir[0].directionIntensity.w * amount * scatter;
    }
    return color;
}

// Distance from the camera where the analytic fog starts (ADR 0171; 0 without volumetric fog): the march's length.
float fogStartDistance()
{
    return max(frame.fogColor.a - 1.0, 0.0);
}

// A ray that never reaches the volumetric fog's volume (fogVolumeEntry).
static const float kNoFogEntry = 1e30;

// Where a ray from height y with unit direction y dirY enters the volumetric fog's volume, the air below `top` (#310,
// WorldEnvironment.VolumetricFogStartHeight; float max without one): 0 from inside it, kNoFogEntry for a ray that never
// reaches it. The march starts there and the analytic fog leaves out the march's stretch from there.
float fogVolumeEntry(float y, float dirY, float top)
{
    if (y <= top)
        return 0.0;
    return dirY < 0.0 ? (y - top) / -dirY : kNoFogEntry;
}

// The analytic fog's optical depth over a straight segment of `segment` metres from height y0 to height y1.
float fogSegmentDepth(float y0, float y1, float segment)
{
    float density = frame.fogParams.x;
    float height = frame.fogParams.y;
    float heightDensity = frame.fogParams.z;
    float dy = y1 - y0;
    if (abs(dy) > 1e-3)
        return segment * (fogHeightIntegral(y1, density, height, heightDensity) - fogHeightIntegral(y0, density, height, heightDensity)) / dy;
    return segment * density * exp(-heightDensity * max(y0 - height, 0.0));
}

// How much the analytic fog covers worldPos seen from the camera (0..1; 0 while fog is off). With volumetric fog the
// march's stretch is left out: from where the ray enters its volume (the camera without a start height) for its length.
// The air before that entry (above the start height, #310) is counted here, in front of the march: an approximation that
// holds while the height fog is thin up there.
float fogAmount(float3 worldPos)
{
    if (frame.fogColor.a == 0.0)
        return 0.0;
    float3 toPoint = worldPos - frame.cameraPosition.xyz;
    float dist = length(toPoint);
    if (dist < 1e-4)
        return 0.0;
    float start = fogStartDistance();
    float entry = start > 0.0 ? min(fogVolumeEntry(frame.cameraPosition.y, toPoint.y / dist, frame.fogStartHeight), dist) : 0.0;
    float marchEnd = min(entry + start, dist);
    float depth = 0.0;
    if (entry > 0.0) // the air above the start height, before the march
        depth = fogSegmentDepth(frame.cameraPosition.y, frame.cameraPosition.y + toPoint.y * (entry / dist), entry);
    if (dist > marchEnd) // the segment from the march's end to the point (the whole ray without volumetric fog)
        depth += fogSegmentDepth(frame.cameraPosition.y + toPoint.y * (marchEnd / dist), worldPos.y, dist - marchEnd);
    return 1.0 - exp(-max(depth, 0.0));
}

// Fogs a surface colour at worldPos as seen from the camera. Unchanged while fog is off (fogColor.a == 0).
float3 applyFog(float3 color, float3 worldPos)
{
    float amount = fogAmount(worldPos);
    if (amount <= 0.0)
        return color;
    float3 toPoint = worldPos - frame.cameraPosition.xyz;
    return lerp(color, fogLight(toPoint / length(toPoint)), amount);
}

// Fogs the sky along a view ray to infinity: only height fog reaches the sky (it thins out upwards), so the horizon
// fades into the fog and the zenith keeps most of its colour. Uniform fog (height density 0) leaves the sky clear.
// `aerialSky` is the sky colour geometry fog follows at this direction (FogAerialPerspective; the shaders without the
// radiance cube cannot sample it, so the sky pass fogs toward its own colour: no seam with the fogged geometry).
float3 applySkyFogAerial(float3 color, float3 dir, float3 aerialSky)
{
    if (frame.fogColor.a == 0.0 || frame.fogParams.z < 1e-5)
        return color;
    float density = frame.fogParams.x;
    float height = frame.fogParams.y;
    float heightDensity = frame.fogParams.z;
    float amount = 1.0; // at or below the horizon the ray never leaves the fog
    if (dir.y > 1e-4)
    {
        float total = density / heightDensity; // the integral to infinite height
        // ADR 0171: after the volumetric fog; from a camera above its start height (#310) an upward ray never enters it.
        float skip = fogVolumeEntry(frame.cameraPosition.y, dir.y, frame.fogStartHeight) == 0.0 ? fogStartDistance() : 0.0;
        float y0 = frame.cameraPosition.y + dir.y * skip;
        float depth = (total - fogHeightIntegral(y0, density, height, heightDensity)) / dir.y;
        amount = 1.0 - exp(-max(depth, 0.0));
    }
    float3 fog = fogLight(dir);
    if (frame.fogAerial > 0.0)
        fog = lerp(fog, aerialSky, frame.fogAerial);
    return lerp(color, fog, amount);
}

float3 applySkyFog(float3 color, float3 dir)
{
    return applySkyFogAerial(color, dir, color);
}
