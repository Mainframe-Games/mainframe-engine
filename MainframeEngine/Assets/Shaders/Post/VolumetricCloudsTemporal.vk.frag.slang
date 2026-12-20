// Volumetric clouds (ADR 0297), pass 2 of 3: temporal reconstruction into a half-resolution history (issue #297). The
// quarter-resolution march traces each texel's ray through a point of its 4 × 4 footprint that moves every frame
// (cloudSubTexel); this pass puts each sample where it was taken instead of at its texel's centre. Each history texel
// gathers the 2 × 2 march texels on its side of its home texel, weighted by a Gaussian of the distance from their sample
// points to its centre (kSampleSigma history texels) and by whether their depths agree with its own (sky with sky,
// surfaces within 5 %), so over the sequence it converges to the clouds at half resolution rather than the footprint's
// mean: averaging whole footprints and upsampling them 4 × drew the clouds as soft blocks. The texel's centre ray
// (unjittered) is reprojected with last frame's unjittered view-projection (frame set 0), at the surface the texel
// stands for or, for the sky, pc.scene.z metres out (the clouds are far: rotation dominates); the history there
// (bilinear) is clipped towards the 3 × 3 march neighbourhood's variance box (mean ± γσ, inside its min/max, every
// channel) and blended with the gathered sample by (1 − weight) × the gather's total weight (at most 1). Off-screen or
// without a history (pc.params.x = 0) the gathered sample passes through; with no cloud in the 3 × 3 march texels the
// result is empty before any depth read.
#include "volumetric_fog.slang"
#include "cloud_samples.slang"

[[vk::binding(0, 1)]] Sampler2D current;            // this frame's march, quarter resolution (point)
[[vk::binding(1, 1)]] Sampler2D history;            // last frame's result, half resolution (bilinear)
[[vk::binding(2, 1)]] Sampler2D<float> sceneDepth;  // point

struct Temporal
{
    float4 params; // x = history weight (0: none), y = clip gamma, zw = this target's size
    float4 scene;  // xy = the scene's size, z = the sky's reprojection distance (m), w = scene pixels per march texel
    float4 march;  // x = the march's noise frame, yz = the march's size, w = scene pixels per history texel
};

[[vk::push_constant]] ConstantBuffer<Temporal> pc;

static const float kSampleSigma = 0.75; // the gather's Gaussian, in history texels

// Distance (m) from the camera to the surface at a full-resolution pixel.
float surfaceDistance(int2 pixel, float depth, float2 sceneSize)
{
    return length(volumetricWorldPosition(pixel, depth, sceneSize) - frame.cameraPosition.xyz);
}

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    int2 texel = int2(fragCoord.xy);
    float2 sceneSize = pc.scene.xy;
    float marchScale = pc.scene.w;
    float historyScale = pc.march.w;
    int2 lastMarch = int2(pc.march.yz) - int2(1);
    float2 centre = (float2(texel) + 0.5) * historyScale; // scene pixels
    int2 home = int2(floor(centre / marchScale));

    float4 samples[9];
    float4 m1 = float4(0.0);
    float4 m2 = float4(0.0);
    float4 lo = float4(1e30);
    float4 hi = float4(-1e30);
    for (int i = 0; i < 9; i++)
    {
        float4 s = current.Load(int3(clamp(home + int2(i % 3 - 1, i / 3 - 1), int2(0), lastMarch), 0));
        samples[i] = s;
        m1 += s;
        m2 += s * s;
        lo = min(lo, s);
        hi = max(hi, s);
    }
    // No cloud around (clear sky, the ground below the horizon): the clip box is empty too, so is the result.
    if (lo.a >= 0.9999 && max(hi.r, max(hi.g, hi.b)) <= 1e-7)
        return float4(0.0, 0.0, 0.0, 1.0);

    int2 pixel = volumetricPixel(texel, sceneSize, int(historyScale));
    float depth = sceneDepth.Load(int3(pixel, 0));
    bool sky = isSky(depth);
    float here = sky ? 0.0 : surfaceDistance(pixel, depth, sceneSize);
    float tolerance = 0.05 * here + 0.05;
    float4 sum = float4(0.0);
    float weights = 0.0;
    float4 nearest = samples[4];
    float nearestDistance = 1e30;
    float invTwoSigma2 = 1.0 / (2.0 * kSampleSigma * kSampleSigma);
    // The 2 × 2 march texels on this texel's side of its home texel: the others' samples are at least 3 scene pixels
    // away, where the Gaussian weighs at most 0.14 (about 0.03 on average), and the gather costs half.
    int2 side = int2(sign(centre - (float2(home) + 0.5) * marchScale));
    for (int k = 0; k < 4; k++)
    {
        int2 o = int2(k & 1, k >> 1) * side;
        int i = (o.y + 1) * 3 + o.x + 1;
        int2 t = clamp(home + o, int2(0), lastMarch);
        // Only texels standing for the same kind of depth: sky with sky, a surface with a surface at its distance.
        int2 tp = volumetricPixel(t, sceneSize, int(marchScale));
        float td = sceneDepth.Load(int3(tp, 0));
        if (isSky(td) != sky)
            continue;
        if (!sky && abs(surfaceDistance(tp, td, sceneSize) - here) > tolerance)
            continue;
        float2 at = (float2(t) + cloudSubTexel(float2(t) + 0.5, pc.march.x)) * marchScale;
        float2 d = (at - centre) / historyScale;
        float d2 = dot(d, d);
        float w = exp(-d2 * invTwoSigma2);
        sum += samples[i] * w;
        weights += w;
        if (d2 < nearestDistance)
        {
            nearestDistance = d2;
            nearest = samples[i];
        }
    }

    float4 c = weights > 1e-4 ? sum / weights : nearest;
    if (pc.params.x <= 0.0)
        return c;

    float3 p;
    if (sky)
    {
        float3 origin, dir;
        volumetricUnjitteredRay(centre, sceneSize, origin, dir);
        p = origin + dir * pc.scene.z;
    }
    else
    {
        p = volumetricWorldPosition(pixel, depth, sceneSize);
    }

    float4 clip = mul(float4(p, 1.0), frame.prevViewProjection);
    if (!(clip.w > 1e-5))
        return c;
    float2 uv = ndcToScreenUv(clip.xy / clip.w);
    if (any(uv < float2(0.0)) || any(uv > float2(1.0)))
        return c;

    float4 mean = m1 / 9.0;
    float4 sigma = sqrt(max(m2 / 9.0 - mean * mean, float4(0.0)));
    float4 boxLo = max(mean - pc.params.y * sigma, lo);
    float4 boxHi = min(mean + pc.params.y * sigma, hi);
    float4 h = clamp(history.SampleLevel(uv, 0.0), boxLo, boxHi);
    return lerp(h, c, (1.0 - pc.params.x) * min(weights, 1.0));
}
