// Distance + height fog (WorldEnvironment's Fog* exports, ADR 0150) from the per-frame data (frame.fogColor,
// frame.fogParams). Density at height y is fogParams.x × exp(−fogParams.z × max(y − fogParams.y, 0)): uniform below the
// fog height, thinning above it (height density 0 = uniform everywhere). The optical depth along the view ray is
// integrated exactly, so it holds wherever the camera is. Sun scatter adds the first directional light's colour to the
// fog when looking towards it (Godot's fog_sun_scatter). fogColor.a is 0 while fog is off, otherwise 1 + the distance from
// the camera where the analytic fog starts: 0 normally; the volumetric fog's length while that view runs it (ADR 0171),
// so the march covers the air before it and this integral the rest, and nothing is counted twice.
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

// The fog's light along the view direction (unit vector from the camera).
float3 fogLight(float3 viewDir)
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
    float scatter = frame.fogParams.w;
    if (scatter > 0.0 && lights.counts.x > 0)
    {
        float3 toSun = -normalize(lights.dir[0].directionIntensity.xyz);
        float amount = pow(max(dot(viewDir, toSun), 0.0), 8.0);
        color += lights.dir[0].color.rgb * lights.dir[0].directionIntensity.w * amount * scatter;
    }
    return color;
}

// Distance from the camera where the analytic fog starts (ADR 0171; 0 without volumetric fog).
float fogStartDistance()
{
    return max(frame.fogColor.a - 1.0, 0.0);
}

// Fogs a surface colour at worldPos as seen from the camera. Unchanged while fog is off (fogColor.a == 0).
float3 applyFog(float3 color, float3 worldPos)
{
    if (frame.fogColor.a == 0.0)
        return color;
    float3 toPoint = worldPos - frame.cameraPosition.xyz;
    float dist = length(toPoint);
    float start = fogStartDistance();
    if (dist < 1e-4 || dist <= start)
        return color;

    // The segment from the start distance to the point (the whole ray without volumetric fog).
    float density = frame.fogParams.x;
    float height = frame.fogParams.y;
    float heightDensity = frame.fogParams.z;
    float y0 = frame.cameraPosition.y + toPoint.y * (start / dist);
    float segment = dist - start;
    float dy = worldPos.y - y0;
    float depth;
    if (abs(dy) > 1e-3)
        depth = segment * (fogHeightIntegral(worldPos.y, density, height, heightDensity) -
                           fogHeightIntegral(y0, density, height, heightDensity)) / dy;
    else
        depth = segment * density * exp(-heightDensity * max(y0 - height, 0.0));
    float amount = 1.0 - exp(-max(depth, 0.0));
    return lerp(color, fogLight(toPoint / dist), amount);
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
        float y0 = frame.cameraPosition.y + dir.y * fogStartDistance(); // ADR 0171: after the volumetric fog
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
