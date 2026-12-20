#include "frame.slang"

// 1: drawn after post-processing into a display-encoded (sRGB values in UNORM) target, a post-processed sub-viewport's
// overlay pass (ADR 0169): sRGB colour and coverage blended as they are, like the UI, and the depth pulled towards the
// camera (afterPostLineDepth). 0: the linear HDR scene target.
[vk::constant_id(0)] const bool kDisplayOutput = false;

[[vk::binding(0, 1)]] Sampler2D uAtlas; // GizmoIconAtlas (sRGB): icons, and a white block the lines and solids sample

struct Push
{
    float4 params; // x = 1 / the view's exposure (ADR 0257: lines that ignore exposure multiply by it), yzw unused
};

[[vk::push_constant]] ConstantBuffer<Push> push;

// A line lying on a surface (a grid or a road guide on the ground) is a camera-facing quad: seen at a grazing angle the
// half nearer the camera would sink into the surface. Lines pull their depth towards the camera by 16 times their
// half-width in pixels (what keeps them whole down to about 3.6 degrees), at least the debug lines' 8 pixels and at most
// 64 pixels' footprint (about 7 % of the view depth at 1080p), so a line well behind a surface stays hidden.
float lineDepth(float depth, float halfWidth)
{
    return depthTowardsCamera(depth, clamp(16.0 * halfWidth, 8.0, 64.0));
}

struct FsOut
{
    float4 color : SV_Target0;
    float depth : SV_DepthGreaterEqual;
};

[shader("fragment")]
FsOut main([[vk::location(0)]] float4 color,
           [[vk::location(1)]] float2 uv,
           [[vk::location(2)]] noperspective float4 segment,
           [[vk::location(3)]] nointerpolation float ignoreExposure,
           float4 fragCoord : SV_Position)
{
    // Distance from the segment (round caps), in pixels; coverage falls off over the last pixel.
    float beyond = max(max(-segment.x, segment.x - segment.w), 0.0);
    float distance = length(float2(beyond, segment.y));
    // Under half a pixel each side a line stays one pixel wide and its alpha drops by the width it lost (Persson's
    // phone-wire AA): a far line is faint, not dashed, and does not crawl as the camera moves.
    float halfWidth = max(segment.z, 0.5);
    float coverage = saturate(halfWidth + 0.5 - distance) * saturate(segment.z * 2.0);
    float4 tex = uAtlas.Sample(uv); // linear (sRGB view)
    float3 rgb = srgbToLinear(color.rgb) * tex.rgb;
    float alpha = saturate(color.a * tex.a * coverage);
    bool line = segment.z < 1e3; // triangles carry a large half-width
    FsOut o;
    if (kDisplayOutput)
    {
        o.color = float4(linearToSrgb(saturate(rgb)), alpha);
        o.depth = line ? lineDepth(fragCoord.z, halfWidth) : afterPostLineDepth(fragCoord.z);
    }
    else
    {
        o.color = float4(ignoreExposure > 0.5 ? rgb * push.params.x : rgb, alpha);
        o.depth = line ? lineDepth(fragCoord.z, halfWidth) : fragCoord.z;
    }

    return o;
}
