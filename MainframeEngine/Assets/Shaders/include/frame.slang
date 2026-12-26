// Per-frame shared set 0, binding 0: the camera (FrameContext / FrameData in C#, std140, 1296 bytes).
// Binding 1 of the same set is the lights UBO (lights.slang, default LIGHTS_SET 0 / LIGHTS_BINDING 1), bindings 2-4 the
// sky lighting (environment.slang), binding 5 the screen-space occlusion (ambient_occlusion.slang: AO, contact shadow,
// bent normal), binding 6 the light probe volume (probes.slang, ADR 0170), binding 7 the terrain macro texture
// (terrain_macro.slang, ADR 0175: a sampled image without a sampler of its own), bindings 8-9 the decals, binding 10 the
// opaque screen-space reflection chain (ssr.slang, ADR 0299: a sampled image read with Load), binding 11 the view's
// clustered lights (light_clusters.slang, ADR 0306: a storage buffer), binding 12 the cloud field (clouds.slang).
// With TAA (ADR 0163) projection, viewProjection and invProjection are jittered; prevViewProjection is last frame's
// unjittered matrix and jitter holds both frames' offsets (unjitterClip, velocityFromClip below).
// Matrices are the C# System.Numerics values (row-major layout): transform with mul(v, M).
#pragma once

#include "common.slang"

struct FrameData
{
    float4x4 view;
    float4x4 projection;
    float4x4 viewProjection;
    float4x4 invProjection;
    float4x4 invViewRotation; // inverse view without translation: camera-relative rays (sky)
    float4 cameraPosition;    // xyz = position (relative to renderOrigin, as every position a shader gets)
    float4 viewport;          // width, height, 1/width, 1/height (pixels)
    float4 clip;              // near, far, time (s), exposure
    float4 wind;              // xyz = world direction the wind blows towards (normalized), w = strength (0 = calm)
    float4 windParams;        // x = frequency (Hz), y = turbulence (0..1), z = noise scale (m), w = unused
    float4 fogColor;          // rgb = linear fog light colour, a = 1 when fog is enabled
    float4 fogParams;         // x = density (1/m), y = height (m, fog base), z = height density (falloff 1/m), w = sun scatter
    float4x4 prevViewProjection; // last frame's unjittered view-projection (this frame's when temporal.y = 0)
    float4 jitter;            // xy = this frame's projection jitter, zw = last frame's (NDC, +Y up; 0 without TAA)
    float4 temporal;          // x = last frame's time (s), y = 1 when the prev* fields are last frame's, z = jitter sample index
    float4 prevWind;          // last frame's wind (foliage motion vectors)
    float4 prevWindParams;    // last frame's windParams
    float4 ambientOcclusion;  // SSAO (ADR 0165): x = light affect, y = AO channel affect, z = 1 when bound, w = the screen-space GI's intensity (ADR 0444); 0 without
    // The light probe volume at binding 6 (ADR 0170; all 0 without one: probesActive() is false).
    float4 probeOrigin;       // xyz = probe (0, 0, 0) (terrain-following: y unused), w = 1 + sky occlusion strength while bound
    float4 probeSpacing;      // xyz = 1 / spacing (1/m), w = layout (0 box, 1 terrain-following)
    float4 probeCounts;       // x, y (layers), z = probes per axis, w = bounce energy
    float4 probeLayers0;      // terrain-following: layer heights above the ground (m), layers 0-3
    float4 probeLayers1;      // layers 4-7
    float4 probeTint;         // rgb = the occlusion tint (linear; LightProbeVolume.OcclusionTint, probeSkyLight), w = further cascades (0 to 2)
    float4 probeCascades[2];  // the cascades after the first (ADR 0448): xyz = probe (0, 0, 0), w = 1 / spacing (1/m)
    // ADR 0174: an upscaled main view samples material textures at the output resolution's level of detail.
    float mipBias;            // log2(render scale): -0.42 at 0.75; 0 at native and in every other view
    float mipScale;           // exp2(mipBias): the factor on UV gradients (materialGrad)
    float fogAerial;          // WorldEnvironment.FogAerialPerspective (fog.slang fogLight): 0 = fogColor, 1 = the sky radiance
    float fogStartHeight;     // the volumetric fog starts below this height (m, #310, fog.slang fogVolumeEntry); float max without one
    // The world's terrain macro texture at binding 7 (ADR 0175, terrain_macro.slang; all 0 without one).
    float4 terrainMacroRect;   // xy = world XZ of the texture's corner (texel 0's edge), zw = 1 / its world size (1/m)
    float4 terrainMacroHeight; // x = the height of code 0 (m), y = metres per height code step, z = texels per side, w = 1 when bound
    // The cloud layer (ADR 0297, clouds.slang; all 0 without clouds: cloudsActive() is false).
    float4 cloudLayer;        // x = base height (world Y, m), y = thickness (m), z = coverage (0..1), w = density (extinction 1/m)
    float4 cloudField;        // xy = drift offset (m, wrapped to the field's period), z = 1 / scale (1/m), w = shadow strength
    float4 cloudSun;          // rgb = the sun's illuminance at the clouds (linear), w = 1 when the Volumetric tier draws them
    float4 cloudSunDirection; // xyz = world direction towards the sun
    float4 cloudMoon;         // rgb = the moon's illuminance at the clouds (linear)
    float4 cloudMoonDirection; // xyz = world direction towards the moon
    // Opaque screen-space reflections at binding 10 (ADR 0299, ssr.slang; all 0 without them).
    float4 screenReflections;     // x = iterations, y = thickness (m), z = distance cap (m, 0 = screen edge), w = chain levels
    float4 screenReflectionsFade; // x = the roughness the fade starts at, y = the roughness cutoff
    // The world's reflection probes (ADR 0307, environment.slang reflectionProbe; count 0 without them), smaller boxes
    // first. Probe i is rows 3i..3i+2: xyz = box min, w = its cube in radianceMap; xyz = box max, w = blend distance (m);
    // xyz = capture position, w = intensity.
    float4 reflectionProbeInfo;   // x = probes, y = the mask of box-projected probes (bit i: probe i)
    float4 reflectionProbes[3 * MAX_REFLECTION_PROBES];
    float4 renderOrigin;          // xyz = the place positions are relative to (docs/rendering/render-origin.md): y = 0, x and z
                                  // whole multiples of 1,024 m; w unused
};

[[vk::binding(0, 0)]] ConstantBuffer<FrameData> frame;

// Patterns fixed to the world (docs/rendering/render-origin.md#patterns). Without the origin they would jump when it moves.
//   A slow, aperiodic one (gusts, macro noise): originToWorld / originToWorldXZ. Good to 4 mm at 50 km.
//   A repeating one (textures, waves): p * k + renderOriginTurns(k). Exact at any distance, since both parts stay small.
float3 originToWorld(float3 p) { return p + frame.renderOrigin.xyz; }
float2 originToWorldXZ(float2 xz) { return xz + frame.renderOrigin.xz; }

// The fraction of dot(renderOrigin.xz, k), for k in repeats per metre. The product is split into 12 bits and the rest, so
// that no bit of it is lost to its whole part.
float renderOriginTurns(float2 k)
{
    float2 n = frame.renderOrigin.xz * (1.0 / 1024.0);
    float2 step = frac(k * 1024.0);
    float2 high = floor(step * 4096.0) * (1.0 / 4096.0);
    float2 turns = frac(n * high) + n * (step - high);
    return frac(turns.x + turns.y);
}

// renderOriginTurns for a texture laid over world XZ: `repeats` per metre along both.
float2 renderOriginUv(float repeats)
{
    return float2(renderOriginTurns(float2(repeats, 0.0)), renderOriginTurns(float2(0.0, repeats)));
}

// ADR 0174: a screen-space UV gradient for a material texture's SampleGrad, scaled by the render scale's mip bias so an
// upscaled view keeps the output resolution's texture sharpness (exactly the gradient at native resolution).
float2 materialGrad(float2 d)
{
    // A select, not a plain multiply: at native resolution the gradient is passed through untouched, so the prepass and
    // the colour shaders keep exactly their old (and each other's) alpha-test coverage under fast-math compilers.
    return frame.mipBias != 0.0 ? d * frame.mipScale : d;
}

float3 materialGrad3(float3 d)
{
    return frame.mipBias != 0.0 ? d * frame.mipScale : d;
}

// Linear view depth from a depth-buffer value (perspective projection; reversed depth, depth.slang).
float linearizeDepth(float depth)
{
    return linearDepthFrom(depth, frame.clip.x, frame.clip.y);
}

// A depth-buffer value moved towards the camera by `pixels` pixels' footprint at its own distance (lines and the grid
// drawn on surfaces, so they do not z-fight them), never past the near plane.
float depthTowardsCamera(float depth, float pixels)
{
    float near = frame.clip.x;
    float far  = frame.clip.y;
    float pixel = 2.0 / (frame.projection[1][1] * frame.viewport.y); // one pixel's footprint per unit of view depth
    if (frame.projection[2][3] == 0.0)
        return orthoDepthTowardsCamera(depth, pixels * pixel, near, far); // orthographic: depth is linear in view depth
    float z = max(linearizeDepth(depth) * (1.0 - pixels * pixel), near);
    return saturate(depthAtLinear(z, near, far));
}

// The depth a line drawn after post-processing (ADR 0169: the grid and debug lines, through the unjittered camera) tests
// against the scene depth with. TAA jittered that depth by up to half a pixel, so a line lying on a surface (a selection
// wireframe, the grid on a floor) would pass and fail from frame to frame; the line is pulled towards the camera by
// 4 pixels' footprint, what a half-pixel shift changes on a surface seen at down to about 7 degrees.
float afterPostLineDepth(float depth)
{
    return depthTowardsCamera(depth, 4.0);
}

// A clip position of this frame's (jittered) viewProjection without the jitter: what the unjittered projection gives.
float4 unjitterClip(float4 clip)
{
    return float4(clip.xy - frame.jitter.xy * clip.w, clip.zw);
}

// Screen UV (0,0 top-left, 1,1 bottom-right; the image's rows) of an NDC position: the main pass flips the viewport, so
// NDC +Y is up and lands on row 0.
float2 ndcToScreenUv(float2 ndc)
{
    return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

// The motion vector of a point (ADR 0163): its screen UV this frame minus last frame, both unjittered, so
// previousUv = uv - velocity. `current` is the unjittered clip position (unjitterClip), `previous` the one through
// prevViewProjection.
float2 velocityFromClip(float4 current, float4 previous)
{
    float2 a = current.xy / current.w;
    float2 b = previous.xy / previous.w;
    return (a - b) * float2(0.5, -0.5);
}
