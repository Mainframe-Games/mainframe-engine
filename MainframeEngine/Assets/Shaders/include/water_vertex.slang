// WaterMaterial3D (ADR 0159): Mesh.vk.vert plus custom0 from the second vertex stream (binding 2, location 9):
// x = water column depth (m), yz = surface flow along the mesh's local X and Z (m/s), w = foam. The flow leaves here in
// world XZ (the model's rotation; water meshes are not scaled). With WaterMaterial3D.WaveDisplacement (ADR 0298) the
// position moves by the open-ocean waves (include/ocean_waves.slang); the rest position's XZ goes to the fragment stage,
// which evaluates the wave normals and ripples there, so they ride the waves.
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
};

struct VsOut
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 outWorldPos;
    [[vk::location(1)]] float3 outNormal;
    [[vk::location(2)]] float2 outUV;
    [[vk::location(3)]] float4 outWater; // x = column depth, yz = world XZ flow, w = foam
    [[vk::location(4)]] float2 outBase;  // world XZ before the waves' displacement
};

// `SURF_PATCH`: the water-scene pipelines, whose set 3 holds the simulated water of a Surf (include/surf_patch.slang).
VsOut waterVertex(VsIn input)
{
    float4x4 model = float4x4(input.inModel0, input.inModel1, input.inModel2, input.inModel3);
    float4 worldPos = mul(float4(input.inPosition, 1.0), model);

    // As Mesh.vk.vert: the cofactor normal matrix, signed by the determinant.
    float3x3 m = (float3x3)model;
    float3x3 cofactor = float3x3(cross(m[1], m[2]), cross(m[2], m[0]), cross(m[0], m[1]));
    float det = dot(m[0], cofactor[0]);
    float3 flow = mul(float3(input.inCustom0.y, 0.0, input.inCustom0.z), m);

    VsOut o;
    o.outBase = worldPos.xz;
    float3 still = worldPos.xyz;
    if (waterWaveDisplacement() && waterWaveHeight() > 0.0)
    {
        // Waves under 4-8 pixels or 2-4 grid cells (the instance's scale: Ocean3D's patches are in cells) are left to the
        // fragment stage's normals. Ocean3D's normals are (0, 1 + w, 0): towards a level's outer edge w morphs the cell
        // to the next level's (twice it), so a seam's two sides get the same waves (#296). Unit normals leave it as is.
        float pixel = 2.0 / (frame.projection[1][1] * frame.viewport.y); // one pixel's footprint per unit of view depth
        float footprint = frame.projection[2][3] == 0.0 ? pixel : pixel * distance(worldPos.xyz, frame.cameraPosition.xyz);
        float cell = length(m[0]) * clamp(length(input.inNormal), 1.0, 2.0);
        OceanSum w = oceanWaves(worldPos.xz, frame.clip.z, 4.0 * footprint, 8.0 * footprint, 2.0 * cell, 4.0 * cell);
        worldPos.xyz += w.offset;
    }
#ifdef SURF_PATCH
    if (waterOcean())
    {
        SurfSample surf = surfAt(o.outBase);
        worldPos.xyz = lerp(worldPos.xyz, still + float3(0.0, surf.height, 0.0), surf.share);
    }
#endif
    o.outWorldPos = worldPos.xyz;
    o.outNormal = mul(input.inNormal, cofactor) * (det < 0.0 ? -1.0 : 1.0);
    o.outUV = input.inUV;
    o.outWater = float4(max(input.inCustom0.x, 0.0), flow.x, flow.z, saturate(input.inCustom0.w));
    o.position = mul(worldPos, frame.viewProjection);
    return o;
}
