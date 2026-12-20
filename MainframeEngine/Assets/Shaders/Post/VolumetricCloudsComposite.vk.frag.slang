// Volumetric clouds (ADR 0297), pass 3 of 3: the composite at full resolution, blended into the HDR scene colour
// (BlendMode.PremultipliedKeepAlpha: rgb = in-scatter + scene × transmittance, the scene's alpha kept). The four
// half-resolution history texels around the pixel are weighted bilinearly × by how close their view depth is to the pixel's,
// as VolumetricFogComposite does (the clouds do not bleed across silhouettes); when none is close, the closest one is
// used. Where one bilinear tap shows the four texels empty (clear sky, the ground below the horizon) it returns before the
// depth reads, and a sky pixel among sky texels takes that tap as it is. Writes the in-scatter and the opacity, so no copy of the scene colour is read or written back.
#include "depth.slang"

[[vk::binding(0, 0)]] Sampler2D clouds;             // the history, half resolution, linear (rgb in-scatter, a transmittance)
[[vk::binding(1, 0)]] Sampler2D<float> sceneDepth;  // point

struct Composite
{
    float4 depth;  // M33, M43, M34, M44 of the projection the scene was drawn with
    float4 params; // x unused, yz = the clouds image's size, w = scene pixels per clouds texel
};

[[vk::push_constant]] ConstantBuffer<Composite> pc;

// View depth (positive, metres) of a depth-buffer value: perspective or orthographic.
float viewDepth(float d)
{
    return (pc.depth.y - d * pc.depth.w) / (pc.depth.x - d * pc.depth.z);
}

[shader("fragment")]
float4 main(float4 fragCoord : SV_Position) : SV_Target0
{
    int2 size = int2(pc.params.yz);
    float scale = pc.params.w;
    // Empty only if all four texels are (in-scatter ≥ 0, transmittance ≤ 1): nothing to blend.
    float4 quick = clouds.SampleLevel(fragCoord.xy / (scale * float2(size)), 0.0);
    if (quick.a >= 0.9999 && max(quick.r, max(quick.g, quick.b)) <= 1e-7)
        return float4(0.0);

    int2 pixel = int2(fragCoord.xy);
    float d = sceneDepth.Load(int3(pixel, 0));
    float z = viewDepth(d);
    bool sky = isSky(d);

    float2 h = fragCoord.xy / scale - 0.5; // this pixel in the clouds image's texel coordinates
    int2 base = int2(floor(h));
    float2 f = h - float2(base);
    if (sky)
    {
        // Sky among sky (most of the clouds): the depth weights are all 1, so the bilinear tap is the upsample.
        bool allSky = true;
        for (int i = 0; i < 4; i++)
        {
            int2 t = clamp(base + int2(i & 1, i >> 1), int2(0), size - int2(1));
            allSky = allSky && isSky(sceneDepth.Load(int3(t * int(scale), 0)));
        }
        if (allSky)
            return float4(quick.rgb, 1.0 - quick.a);
    }
    float tolerance = 0.05 * z + 0.05;
    float4 sum = float4(0.0);
    float weights = 0.0;
    float4 closest = float4(0.0, 0.0, 0.0, 1.0);
    float closestDelta = 1e30;
    for (int i = 0; i < 4; i++)
    {
        int2 o = int2(i & 1, i >> 1);
        int2 t = clamp(base + o, int2(0), size - int2(1));
        float td = sceneDepth.Load(int3(t * int(scale), 0));
        float4 s = clouds.Load(int3(t, 0));
        // Sky against sky matches; sky against a surface never does.
        float delta = isSky(td) == sky ? (sky ? 0.0 : abs(viewDepth(td) - z)) : 1e20;
        float bilinear = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        float w = bilinear * max(1.0 - delta / tolerance, 0.0);
        sum += s * w;
        weights += w;
        if (delta < closestDelta)
        {
            closestDelta = delta;
            closest = s;
        }
    }

    float4 v = weights > 1e-4 ? sum / weights : closest;
    return float4(v.rgb, 1.0 - v.a);
}
