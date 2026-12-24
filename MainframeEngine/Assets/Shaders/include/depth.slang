// The main views' depth convention (ADR 0288; DepthConvention.cs in C#): reversed depth, 1 at the near plane and 0 at
// the far plane, cleared to 0. Shaders never compare a depth with a literal or pick min/max themselves: they use these.
// Shadow maps keep standard depth (shadows.slang).
#pragma once

static const float kDepthNear = 1.0;
static const float kDepthFar = 0.0;

// True where nothing was drawn (the cleared far value: sky).
bool isSky(float depth)
{
    return depth <= kDepthFar;
}

// The depth of whichever of two samples is closer to the camera.
float nearerDepth(float a, float b)
{
    return max(a, b);
}

// The depth of whichever of two samples is farther from the camera.
float fartherDepth(float a, float b)
{
    return min(a, b);
}

// True when depth a is closer to the camera than depth b.
bool isNearer(float a, float b)
{
    return a > b;
}

// Linear view depth (positive metres) from a depth-buffer value, for a perspective projection with these planes.
float linearDepthFrom(float depth, float near, float far)
{
    return near * far / (near + depth * (far - near));
}

// The depth-buffer value at linear view depth z (the inverse of linearDepthFrom).
float depthAtLinear(float z, float near, float far)
{
    return near * (far - z) / (z * (far - near));
}

// How far a clip-space position is inside the near plane (≥ 0: in front of it) and inside the far plane (≥ 0).
float clipInsideNear(float4 clip)
{
    return clip.w - clip.z;
}

float clipInsideFar(float4 clip)
{
    return clip.z;
}

// An orthographic projection's depth moved towards the camera by a view distance (depth is linear in view depth there).
float orthoDepthTowardsCamera(float depth, float distance, float near, float far)
{
    return saturate(depth + distance / (far - near));
}
