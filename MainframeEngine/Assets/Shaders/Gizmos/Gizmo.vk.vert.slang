// Gizmos and world lines (GizmoDrawList): world-space triangles, and lines expanded here into screen-space quads with a
// width in pixels or metres. Drawn with the shared set 0 camera (frame.viewProjection, frame.projection, frame.viewport).
#include "frame.slang"

struct VsOut
{
    float4 position : SV_Position;
    [[vk::location(0)]] float4 color;
    [[vk::location(1)]] float2 uv;
    // Lines: x = along the segment from its lexicographically first end (pixels), y = across it (pixels), z = half the
    // width (pixels, may be under half a pixel), w = the segment's length in pixels. Triangles: (0, 0, large, 0), full coverage.
    [[vk::location(2)]] noperspective float4 segment;
    [[vk::location(3)]] nointerpolation float ignoreExposure; // 1: the fragment divides by the view's exposure
};

bool lexLess(float3 u, float3 v)
{
    return u.x != v.x ? u.x < v.x : (u.y != v.y ? u.y < v.y : u.z < v.z);
}

[shader("vertex")]
VsOut main([[vk::location(0)]] float3 inPosition,
           [[vk::location(1)]] float3 inOther,  // the other end of this vertex's line
           [[vk::location(2)]] float4 inColor,  // sRGB, straight alpha
           [[vk::location(3)]] float2 inUv,
           [[vk::location(4)]] float4 inLine)   // x = side (±1), y = width, z = 1: metres (else pixels), w = 1: ignore
                                                // exposure; 0 = a triangle vertex
{
    VsOut o;
    o.color = inColor;
    o.uv = inUv;
    o.ignoreExposure = inLine.w;
    float4 p = mul(float4(inPosition, 1.0), frame.viewProjection);
    if (inLine.y <= 0.0)
    {
        o.position = p;
        o.segment = float4(0.0, 0.0, 1e4, 0.0);
        return o;
    }

    // Clip the segment to the near plane (clipInsideNear, depth.slang) so an end behind the camera does not flip the
    // direction.
    float4 q = mul(float4(inOther, 1.0), frame.viewProjection);
    float np = clipInsideNear(p), nq = clipInsideNear(q);
    if (np < 0.0 && nq < 0.0)
    {
        o.position = float4(0.0, 0.0, -1.0, 1.0); // both ends behind the camera: nothing
        o.segment = float4(0.0);
        return o;
    }

    if (np < 0.0)
        p = lerp(p, q, np / (np - nq));
    else if (nq < 0.0)
        q = lerp(q, p, nq / (nq - np));

    // Both ends work in the frame of the segment from its lexicographically first end to the other, so they agree on
    // which side is which and on the along coordinate.
    bool first = lexLess(inPosition, inOther);
    float2 halfSize = frame.viewport.xy * 0.5;
    float2 ps = p.xy / p.w * halfSize; // pixels from the centre
    float2 qs = q.xy / q.w * halfSize;
    float2 delta = first ? qs - ps : ps - qs;
    float len = length(delta);
    float2 dir = len > 1e-4 ? delta / len : float2(1.0, 0.0);
    float2 normal = float2(-dir.y, dir.x);
    // A width in metres becomes pixels at this end's distance (projection[1][1]·height/2 pixels per metre at w = 1; an
    // orthographic w is 1). It is 1/w, so linear in screen space: interpolated noperspective it is exact along the
    // segment. The fragment shader keeps a line under a pixel one pixel wide and fades it (Persson's phone-wire AA).
    float halfWidth = inLine.y * 0.5;
    if (inLine.z > 0.5)
        halfWidth *= frame.projection[1][1] * frame.viewport.y * 0.5 / p.w;
    float ext = max(halfWidth, 0.5) + 1.0; // one more pixel for the anti-aliased edge
    float2 offset = normal * (inLine.x * ext) + dir * (first ? -ext : ext);

    o.position = float4((ps + offset) / halfSize * p.w, p.z, p.w);
    o.segment = float4(first ? -ext : len + ext, inLine.x * ext, halfWidth, len);
    return o;
}
