// Volumetric fog (ADR 0171): what the march and the temporal pass share. A half-resolution texel stands for the view ray
// through its centre (full-resolution position (texel + 0.5) × scale, through the unjittered projection) and reads the
// depth of the full-resolution pixel at twice its coordinates (its top-left one): the march ends that ray at that pixel's
// surface distance, the temporal pass reprojects the same point and the composite weighs the four texels around a pixel
// (bilinearly about their centres) by how close their depths are to its own. Surface positions come from the view's frame
// set (set 0): its jittered inverse projection and inverse view rotation, as the scene pass drew the depth. Needs
// frame.slang.
#pragma once

#include "frame.slang"

// The full-resolution pixel a texel of the fog's targets stands for: `scale` is 2 at half resolution (High), 4 at
// quarter (Medium, ADR 0276).
int2 volumetricPixel(int2 texel, float2 sceneSize, int scale)
{
    return min(texel * scale, int2(sceneSize) - int2(1));
}

// A depth-buffer value at a full-resolution pixel (its centre), from the camera (world axes).
float3 volumetricFromCamera(int2 pixel, float depth, float2 sceneSize)
{
    float2 uv = (float2(pixel) + 0.5) / sceneSize;
    float4 ndc = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, depth, 1.0); // NDC +Y is up and lands on row 0
    float4 view = mul(ndc, frame.invProjection);
    view.xyz /= view.w;
    return mul(float4(view.xyz, 0.0), frame.invViewRotation).xyz;
}

// World position of a depth-buffer value at a full-resolution pixel (its centre).
float3 volumetricWorldPosition(int2 pixel, float depth, float2 sceneSize)
{
    return frame.cameraPosition.xyz + volumetricFromCamera(pixel, depth, sceneSize);
}

// The view ray through a full-resolution pixel: its start on the near plane and its unit direction. A perspective camera's
// rays start at the camera (near plane, within millimetres); an orthographic camera's run parallel. The direction is taken
// before the camera's position is added: the two points are centimetres apart, and a position a kilometre out rounds that away.
void volumetricRay(int2 pixel, float2 sceneSize, out float3 origin, out float3 direction)
{
    float3 near = volumetricFromCamera(pixel, kDepthNear, sceneSize);
    float3 far = volumetricFromCamera(pixel, 0.5, sceneSize); // any depth past the near plane (the far one may be at infinity)
    origin = frame.cameraPosition.xyz + near;
    direction = normalize(far - near);
}

// The view ray through a continuous full-resolution position (pixels, the image's rows) of the unjittered projection:
// the jitter TAA put in the inverse projection is taken back out, so the ray does not move from frame to frame (the
// clouds' own sub-texel jitter, ADR 0297). Its start on the near plane and its unit direction.
void volumetricUnjitteredRay(float2 position, float2 sceneSize, out float3 origin, out float3 direction)
{
    float2 uv = position / sceneSize;
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0) + frame.jitter.xy; // the jittered projection's NDC of that ray
    float4 nearView = mul(float4(ndc, kDepthNear, 1.0), frame.invProjection);
    float4 farView = mul(float4(ndc, 0.5, 1.0), frame.invProjection);
    float3 near = mul(float4(nearView.xyz / nearView.w, 0.0), frame.invViewRotation).xyz;
    float3 far = mul(float4(farView.xyz / farView.w, 0.0), frame.invViewRotation).xyz;
    origin = frame.cameraPosition.xyz + near;
    direction = normalize(far - near);
}
