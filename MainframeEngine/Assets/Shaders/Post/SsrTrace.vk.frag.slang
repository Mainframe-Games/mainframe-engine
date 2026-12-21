// The opaque screen-space reflection trace at half resolution (ADR 0299, docs/rendering/screen-space-reflections.md): per
// texel of the chain's layer 0 (ScreenSpaceReflections in C#), the nearest of its 2 × 2 prepass pixels: its view
// position and its normal rebuilt from the full-precision prepass depth (the neighbours on the side that continues the
// surface, as GTAO does; normal maps are not seen: the half-float chain is too coarse for normals), the reflected ray
// traced (hiz.slang) over this frame's pyramid, and last frame's colour read where the hit was last frame. Writes layer 1 level 0: rgb = the
// reflected colour × the confidence, a = the confidence (0: missed, sky, off screen). The roughness cut-off and fade
// apply in the lit shaders (ssr.slang), which know the surface's roughness. Set 0 is the view's frame set. Paired with
// Post/Fullscreen.vk.vert.
#include "frame.slang"
#include "depth.slang"
#include "hiz.slang"

[[vk::binding(0, 1)]] Sampler2D chain;      // layer 0, every level: rgb last frame's colour, a this frame's nearest depth
[[vk::binding(0, 2)]] Sampler2D sceneDepth; // the prepass depth (reversed, full resolution)

static const float kSkyDepth = 60000.0;

struct ChainDepth : IHizDepth
{
    float depthAt(int2 texel, int level) { return chain.Load(int3(texel, level - 1)).a; }
};

// Interleaved gradient noise (Jimenez 2014): the trace's start jitter per pixel.
float ssrNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))));
}

// Last frame's colour at screen UV `uv` (layer 0 level 0), four Loads blended bilinearly.
float3 history(float2 uv)
{
    int2 size = hizLevelSize(1);
    int2 last = size - 1;
    float2 p = uv * float2(size) - 0.5;
    float2 f = frac(p);
    int2 i = int2(floor(p));
    float3 a = chain.Load(int3(clamp(i, int2(0), last), 0)).rgb;
    float3 b = chain.Load(int3(clamp(i + int2(1, 0), int2(0), last), 0)).rgb;
    float3 c = chain.Load(int3(clamp(i + int2(0, 1), int2(0), last), 0)).rgb;
    float3 d = chain.Load(int3(clamp(i + int2(1, 1), int2(0), last), 0)).rgb;
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// The view-space position of full-resolution pixel `px` from the prepass depth.
float3 viewAt(int2 px)
{
    float d = sceneDepth.Load(int3(clamp(px, int2(0), int2(frame.viewport.xy) - 1), 0)).r;
    float2 uv = (float2(px) + 0.5) * frame.viewport.zw;
    float4 q = mul(float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0), frame.invProjection);
    return q.xyz / q.w;
}

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    // x = iterations, y = thickness, z = distance cap (0: the screen edge), w = the chain's levels (0: off).
    float4 trace = frame.screenReflections;
    int2 texel = int2(fragCoord.xy);
    ChainDepth source;
    float depth = source.depthAt(texel, 1);
    if (trace.w < 1.0 || depth >= kSkyDepth)
        return float4(0.0);

    // The nearest of the texel's 2 × 2 pixels (the one the pyramid kept), and its normal from its neighbours.
    int2 px = texel * 2;
    float best = sceneDepth.Load(int3(px, 0)).r;
    [unroll]
    for (int k = 1; k < 4; k++)
    {
        int2 q = texel * 2 + int2(k & 1, k >> 1);
        float d = sceneDepth.Load(int3(min(q, int2(frame.viewport.xy) - 1), 0)).r;
        if (d > best) // reversed depth: larger is nearer
        {
            best = d;
            px = q;
        }
    }
    float3 viewPos = viewAt(px);
    float3 pr = viewAt(px + int2(1, 0)), pl = viewAt(px - int2(1, 0));
    float3 pd = viewAt(px + int2(0, 1)), pu = viewAt(px - int2(0, 1));
    float3 dx = abs(pr.z - viewPos.z) < abs(viewPos.z - pl.z) ? pr - viewPos : viewPos - pl;
    float3 dy = abs(pd.z - viewPos.z) < abs(viewPos.z - pu.z) ? pd - viewPos : viewPos - pu;
    float3 N = normalize(cross(dx, dy));
    if (dot(N, viewPos) > 0.0)
        N = -N; // the visible side faces the camera
    float3 R = reflect(normalize(viewPos), N);
    HizHit hit = hizTrace(source, viewPos, R, trace.z > 0.0 ? trace.z : frame.clip.y, 1, int(trace.w),
                          int(trace.x), trace.y, ssrNoise(fragCoord.xy), true); // leave its own surface
    if (hit.confidence <= 0.0)
        return float4(0.0);

    // Where the hit was last frame: its world position through last frame's view-projection (camera motion only).
    int2 baseSize = hizLevelSize(1);
    float hitDepth = source.depthAt(clamp(int2(hit.uv * float2(baseSize)), int2(0), baseSize - 1), 1);
    float3 hitView = hizViewPosition(hit.uv, hitDepth);
    float3 hitWorld = mul(float4(hitView, 0.0), frame.invViewRotation).xyz + frame.cameraPosition.xyz;
    float4 previous = mul(float4(hitWorld, 1.0), frame.prevViewProjection);
    if (previous.w <= 0.0)
        return float4(0.0);
    float2 previousUv = ndcToScreenUv(previous.xy / previous.w);
    float2 edge = abs(previousUv * 2.0 - 1.0);
    if (max(edge.x, edge.y) >= 1.0)
        return float4(0.0);

    float2 hitEdge = abs(hit.uv * 2.0 - 1.0);
    float weight = hit.confidence
        * (1.0 - smoothstep(0.85, 1.0, max(max(edge.x, edge.y), max(hitEdge.x, hitEdge.y))))
        * (1.0 - smoothstep(0.8, 1.0, hit.spent));
    if (trace.z > 0.0)
        weight *= 1.0 - smoothstep(0.8, 1.0, hit.t);
    return float4(history(previousUv) * weight, weight);
}
