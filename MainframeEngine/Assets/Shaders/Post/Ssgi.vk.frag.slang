// Screen-space global illumination, pass 1 (ADR 0444): one bounce of diffuse light per half-resolution texel, from the
// prepass depth and last frame's lit colour (the SSR chain's history, reprojected), with a visibility bitmask (Therrien,
// Levesque and Gilet 2023, "Screen Space Indirect Lighting with Visibility Bitmask"). Per slice, the half circle around
// the projected normal is 32 sectors. Each sample, near to far, covers the sectors between its front and its back
// (`thickness` behind it): those not covered yet see its light, so a thin object hides only what is behind it.
//   E / pi = mean over slices of the sum of L x (n . l) x |sin(angle to the view vector)| x (new sectors x pi / 32)
// (the solid angle of a slice's arc; 1 for a uniform white surrounding). Light from the back of a surface does not count:
// the image shows its front. Sectors no sample covers add nothing: that light is the sky's and the probes'.
// Output RGBA16F: rgb = E / pi, a = linear depth (kSsgiSky for the sky). Set 0 is the view's frame set.
#include "ssgi.slang"

[[vk::binding(0, 1)]] Sampler2D chain;             // ScreenSpaceReflections' layer 0: rgb last frame's colour, with levels
[[vk::binding(0, 2)]] Sampler2D<float> sceneDepth; // the prepass depth, full resolution

static const int kSlices = 2;
static const int kSteps = 8;

// History texels above this do not get brighter: one glint would leave a blotch.
static const float kMaxRadiance = 64.0;

// The denoise's first pass holds each of the 16 rotations once (as GTAO's).
static const uint kBayer[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

float fastAcos(float x)
{
    float a = abs(x);
    float r = (-0.156583 * a + PI * 0.5) * sqrt(saturate(1.0 - a));
    return x >= 0.0 ? r : PI - r;
}

float3 positionAt(int2 p, int2 size)
{
    int2 q = clamp(p, int2(0), size - 1);
    return ssgiViewPosition(q, sceneDepth.Load(int3(q, 0)));
}

// The normal of the surface at p, facing the camera: per axis, the neighbour that continues the surface.
float3 normalAt(int2 p, float3 P, int2 size)
{
    float3 l = positionAt(p - int2(1, 0), size), r = positionAt(p + int2(1, 0), size);
    float3 u = positionAt(p - int2(0, 1), size), d = positionAt(p + int2(0, 1), size);
    bool useLeft = p.x + 1 >= size.x || (p.x > 0 && abs(P.z - l.z) < abs(r.z - P.z));
    bool useUp = p.y + 1 >= size.y || (p.y > 0 && abs(P.z - u.z) < abs(d.z - P.z));
    // Named, as in Gtao: slangc 2026.1 made cross() of two inline ?: zero.
    float3 dx = useLeft ? P - l : r - P; // towards +x
    float3 dy = useUp ? P - u : d - P;   // down the screen
    float3 n = cross(dy, dx);
    float len = length(n);
    n = len > 1e-12 ? n / len : -normalize(P);
    return dot(n, P) > 0.0 ? -n : n;
}

// Last frame's colour of a view-space point, `level` levels down; 0 where last frame did not show it.
float3 history(float3 view, int level)
{
    float3 world = mul(float4(view, 0.0), frame.invViewRotation).xyz + frame.cameraPosition.xyz;
    float4 clip = mul(float4(world, 1.0), frame.prevViewProjection);
    if (clip.w <= 0.0)
        return float3(0.0);
    float2 uv = ndcToScreenUv(clip.xy / clip.w);
    if (any(uv < float2(0.0)) || any(uv >= float2(1.0)))
        return float3(0.0);
    uint w, h, levels;
    chain.GetDimensions(uint(level), w, h, levels);
    float3 c = chain.Load(int3(int2(uv * float2(float(w), float(h))), min(level, int(levels) - 1))).rgb;
    return any(isnan(c)) ? float3(0.0) : clamp(c, float3(0.0), float3(kMaxRadiance));
}

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    int2 size = int2(frame.viewport.xy);
    int2 hp = int2(fragCoord.xy);
    int2 p = min(hp * 2, size - 1);
    float depth = sceneDepth.Load(int3(p, 0));
    if (isSky(depth))
        return float4(0.0, 0.0, 0.0, kSsgiSky);

    float3 P = ssgiViewPosition(p, depth);
    float3 V = normalize(-P);
    float3 N = normalAt(p, P, size);
    float radius = ssgi.march.x;
    float radiusPx = min(radius * frame.projection[1][1] * 0.5 * frame.viewport.y / max(-P.z, 1e-3), ssgi.march.y);
    if (!(radiusPx >= 2.0))
        return float4(0.0, 0.0, 0.0, -P.z);

    uint2 q = uint2(hp) & 3u;
    float index = float(kBayer[q.y * 4u + q.x]);
    float temporal = frame.temporal.z;
    float rotation = frac((index + 0.5) / 16.0 + temporal * 0.618034);
    float jitter = frac(index * 0.381966 + 0.5 + temporal * 0.754878);
    float sectorNoise = frac(index * 0.569840 + 0.25 + temporal * 0.436); // sector edges are rounded either way evenly
    float thickness = ssgi.march.z + 0.01 * -P.z;
    float2 centre = float2(p) + 0.5;
    float3 light = float3(0.0);

    for (int s = 0; s < kSlices; s++)
    {
        float phi = (float(s) + rotation) * PI / float(kSlices);
        float2 omega = float2(cos(phi), sin(phi));         // on screen (+y down)
        float3 direction = float3(omega.x, -omega.y, 0.0); // in view space (+y up)
        float3 ortho = direction - dot(direction, V) * V;
        float3 axis = normalize(cross(ortho, V));
        float3 projectedN = N - axis * dot(N, axis);
        float projectedLength = length(projectedN);
        float n = (dot(ortho, projectedN) < 0.0 ? -1.0 : 1.0) * fastAcos(saturate(dot(projectedN, V) / max(projectedLength, 1e-4)));

        uint covered = 0u;
        for (int j = 0; j < kSteps; j++)
        {
            float t = (float(j) + jitter) / float(kSteps);
            float along = max(t * t * radiusPx, 2.0 * float(j) + 2.0);
            int level = clamp(int(log2(max(along * 0.125, 1.0))), 0, 3);
            [unroll]
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? 1.0 : -1.0;
                int2 at = int2(floor(centre + omega * (along * sign)));
                if (any(at < int2(0)) || any(at >= size))
                    continue;
                float d = sceneDepth.Load(int3(at, 0));
                if (isSky(d))
                    continue;
                float3 S = ssgiViewPosition(at, d);
                float3 delta = S - P;
                float distance = length(delta);
                if (distance > radius || distance < 1e-4)
                    continue;
                float3 L = delta / distance;
                float c = clamp(dot(L, V), -1.0, 1.0);
                float back = clamp(dot(normalize(delta - V * thickness), V), -1.0, 1.0);
                float a0 = saturate((sign * fastAcos(c) - n) / PI + 0.5);
                float a1 = saturate((sign * fastAcos(back) - n) / PI + 0.5);
                uint first = min(uint(min(a0, a1) * 32.0 + sectorNoise), 32u);
                uint last = min(uint(max(a0, a1) * 32.0 + sectorNoise), 32u);
                if (last <= first)
                    continue;
                uint bits = (last - first >= 32u ? 0xFFFFFFFFu : ((1u << (last - first)) - 1u) << first) & ~covered;
                covered |= bits;
                float facing = dot(N, L);
                if (bits == 0u || facing <= 0.0)
                    continue;
                float front = smoothstep(-0.2, 0.1, -dot(normalAt(at, S, size), L));
                if (front <= 0.0)
                    continue;
                float fade = 1.0 - smoothstep(0.7, 1.0, distance / radius);
                float weight = facing * sqrt(saturate(1.0 - c * c)) * (float(countbits(bits)) * PI / 32.0) * front * fade;
                light += history(S, level) * weight;
            }
        }
    }

    return float4(light / float(kSlices), -P.z);
}
