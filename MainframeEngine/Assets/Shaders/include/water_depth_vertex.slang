// The depth and motion of WaterMaterial3D for an upscaler (docs/rendering/post-processing.md#dlss): Water.vk.vert's
// position (it draws over its own depth, so keep the expressions identical), and for the velocity where the ripples of
// this point were last frame: the model and the waves of then, upstream by the flow that carries the near ripples
// (waterFlow in include/water.slang; the far layer runs at half of it). With Mesh/MeshDepth.vk.frag.
#pragma once

#include "frame.slang"
#include "ocean_waves.slang"

struct VsIn
{
    [[vk::location(0)]] float3 inPosition;
    [[vk::location(1)]] float3 inNormal;
    [[vk::location(2)]] float2 inUV;
    // System.Numerics row-vector matrix, uploaded as-is: its rows are the rows of the Slang matrix.
    [[vk::location(3)]] float4 inModel0;
    [[vk::location(4)]] float4 inModel1;
    [[vk::location(5)]] float4 inModel2;
    [[vk::location(6)]] float4 inModel3;
    [[vk::location(9)]] float4 inCustom0;
    [[vk::location(10)]] float4 inPrevModel0;
    [[vk::location(11)]] float4 inPrevModel1;
    [[vk::location(12)]] float4 inPrevModel2;
    [[vk::location(13)]] float4 inPrevModel3;
};

struct VsOut
{
    float4 position : SV_Position;
    [[vk::location(0)]] float2 outUV;
    [[vk::location(1)]] float4 outCurrent;
    [[vk::location(2)]] float4 outPrevious;
    [[vk::location(3)]] float outAlpha;
#ifdef SURF_PATCH
    [[vk::location(4)]] float2 outBase; // as in water_vertex.slang
#endif
};

// `SURF_PATCH`: as in water_vertex.slang.
VsOut waterDepthVertex(VsIn input)
{
    float4x4 model = float4x4(input.inModel0, input.inModel1, input.inModel2, input.inModel3);
    float4 worldPos = mul(float4(input.inPosition, 1.0), model);
    float4x4 prevModel = float4x4(input.inPrevModel0, input.inPrevModel1, input.inPrevModel2, input.inPrevModel3);
    float4 prevWorldPos = mul(float4(input.inPosition, 1.0), prevModel);

    float2 base = worldPos.xz;
    float3 still = worldPos.xyz;
    float3 prevStill = prevWorldPos.xyz;
    float3x3 m = (float3x3)model;
    if (waterWaveDisplacement() && waterWaveHeight() > 0.0)
    {
        float pixel = 2.0 / (frame.projection[1][1] * frame.viewport.y); // one pixel's footprint per unit of view depth
        float footprint = frame.projection[2][3] == 0.0 ? pixel : pixel * distance(worldPos.xyz, frame.cameraPosition.xyz);
        float cell = length(m[0]) * clamp(length(input.inNormal), 1.0, 2.0);
        OceanSum w = oceanWaves(worldPos.xz, frame.clip.z, 4.0 * footprint, 8.0 * footprint, 2.0 * cell, 4.0 * cell);
        OceanSum before = oceanWaves(prevWorldPos.xz, frame.temporal.x, 4.0 * footprint, 8.0 * footprint, 2.0 * cell, 4.0 * cell);
        worldPos.xyz += w.offset;
        prevWorldPos.xyz += before.offset;
    }

    // The clock wraps every hour: that frame counts as still.
    float dt = frame.temporal.y > 0.5 ? max(frame.clip.z - frame.temporal.x, 0.0) : 0.0;
#ifdef SURF_PATCH
    // The simulated water: its bubbles and streaks ride the flow, so a point came from upstream, and it rose by as much as the water ran
    // together under it.
    if (waterOcean())
    {
        SurfSample surf = surfAt(base);
        if (surf.share > 0.0)
        {
            const float APART = 0.4; // metres
            float2 x = surfAt(base + float2(APART, 0.0)).flow - surfAt(base - float2(APART, 0.0)).flow;
            float2 z = surfAt(base + float2(0.0, APART)).flow - surfAt(base - float2(0.0, APART)).flow;
            float rise = clamp(-max(surf.depth, 0.0) * (x.x + z.y) / (2.0 * APART), -3.0, 3.0);
            worldPos.xyz = lerp(worldPos.xyz, still + float3(0.0, surf.height, 0.0), surf.share);
            float3 upstream = float3(surf.flow.x, rise, surf.flow.y) * dt;
            prevWorldPos.xyz = lerp(prevWorldPos.xyz, prevStill + float3(0.0, surf.height, 0.0) - upstream, surf.share);
        }
    }
#endif
    float2 flow = mul(float3(input.inCustom0.y, 0.0, input.inCustom0.z), m).xz * material.params.y // waterFlowScale
                + frame.wind.xz * (frame.wind.w * material.pbr.z);                                 // waterWindDrift
    prevWorldPos.xz -= flow * dt;

    VsOut o;
    o.outUV = input.inUV;
    o.outAlpha = 1.0;
#ifdef SURF_PATCH
    o.outBase = base;
#endif
    o.position = mul(worldPos, frame.viewProjection);
    o.outCurrent = unjitterClip(o.position);
    o.outPrevious = mul(prevWorldPos, frame.prevViewProjection);
    return o;
}
