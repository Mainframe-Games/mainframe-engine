// WaterMaterial3D's shared helpers (ADR 0159, ADR 0173): the parameters packed into the material block
// (MaterialParams.From(WaterMaterial3D)), the flow-advected ripple normals, the glints of every light and the light
// arriving at the water. Water/Water.vk.frag (the look without scene textures) and Water/WaterScene.vk.frag (refraction,
// screen-space reflections and caustics through the scene colour and depth copy) both include it.
#pragma once

#include "frame.slang"
#include "shadows.slang"
#include "lights.slang"
#include "material.slang"
#include "ocean_waves.slang"
#include "hex_tiling.slang"

// The water parameters inside the material block.
float3 waterScatterColor() { return material.albedo.rgb; }   // linear
float  waterScatterStrength() { return material.albedo.a; }
float3 waterAbsorption() { return material.emission.rgb; }     // per metre
float  waterReflectionStrength() { return material.emission.a; }
float  waterInvScaleNear() { return material.uvTransform.x; }  // 1 / metres per repeat
float  waterInvScaleFar() { return material.uvTransform.y; }
float  waterNormalStrength() { return material.uvTransform.z; }
float  waterRoughness() { return material.uvTransform.w; }
float  waterFlowCycle() { return material.params.x; }          // seconds
float  waterFlowScale() { return material.params.y; }
float  waterShoreFoam() { return material.params.z; }          // column metres
float  waterFoamStrength() { return material.params.w; }
float  waterInvFoamScale() { return material.pbr.x; }
float  waterSoftEdge() { return material.pbr.y; }              // column metres
float  waterWindDrift() { return material.pbr.z; }

static const float kWaterF0 = 0.02; // IOR 1.33
static const float kFoamBand = 0.12; // ribbon UV.u from either edge where bank foam starts

struct FsIn
{
    [[vk::location(0)]] float3 inWorldPos;
    [[vk::location(1)]] float3 inNormal;
    [[vk::location(2)]] float2 inUV;
    [[vk::location(3)]] float4 inWater; // x = column depth, yz = world XZ flow (m/s), w = foam
    [[vk::location(4)]] float2 inBase;  // world XZ before the waves' displacement (= inWorldPos.xz without it)
};

float3 waterTap(float2 uv, float2 duvdx, float2 duvdy)
{
    return unpackNormal(normalTexture.SampleGrad(materialSampler, uv, duvdx, duvdy));
}

// The far layer's rotation (36.87°): its ripples never line up with the near layer's.
static const float2x2 kFarRotation = float2x2(0.8, -0.6, 0.6, 0.8);

// renderOriginUv of a texture turned by kFarRotation (frame.slang: patterns fixed to the world).
float2 waterFarOrigin(float repeats)
{
    return float2(renderOriginTurns(kFarRotation[0] * repeats), renderOriginTurns(kFarRotation[1] * repeats));
}

// Ripple normal in tangent space (+Y = towards −Z in world XZ): two scales of the normal map, each advected along the
// flow in two phases (Vlachos, "Water Flow in Portal 2"), whiteout-blended.
float3 waterRipples(float2 xz, float2 dx, float2 dy, float2 off0, float2 off1, float w0, float w1)
{
    float near = waterInvScaleNear();
    float far = waterInvScaleFar();
    float2 nearOrigin = renderOriginUv(near);
    float2 farOrigin = waterFarOrigin(far);
    float3 n0 = waterTap((xz - off0) * near + nearOrigin, dx * near, dy * near) * w0 +
                waterTap((xz - off1) * near + nearOrigin, dx * near, dy * near) * w1;
    float2 f0 = mul(kFarRotation, xz - off0 * 0.5) * far + farOrigin;
    float2 f1 = mul(kFarRotation, xz - off1 * 0.5) * far + farOrigin;
    float2 fdx = mul(kFarRotation, dx) * far;
    float2 fdy = mul(kFarRotation, dy) * far;
    float3 n1 = waterTap(f0, fdx, fdy) * w0 + waterTap(f1, fdx, fdy) * w1;
    n1.xy = mul(n1.xy, kFarRotation) * 0.6; // back from the rotated frame; the swell is gentler than the ripples
    float3 n = float3(n0.xy + n1.xy, max(n0.z * n1.z, 1e-3));
    n.xy *= waterNormalStrength();
    return normalize(n);
}

// One ripple layer lookup: plain, or hex-tiled (WaterMaterial3D.AntiTiling, include/hex_tiling.slang). The map's +Y
// points towards −v, so a lookup rotated by θ in UV turns its normal back by +θ in the map's frame.
// `origin` and `fraction`: the render origin's UV, whole and modulo 1 (hexTiling).
float3 waterTapTiled(float2 uv, float2 duvdx, float2 duvdy, bool hex, float2 origin, float2 fraction)
{
    if (!hex)
        return waterTap(uv + fraction, duvdx, duvdy);
    HexTiling h = hexTiling(uv, origin, fraction);
    float3 weights = hexWeights(h, float3(1.0));
    float3 n = float3(0.0);
    for (int k = 0; k < 3; k++)
    {
        float3 t = waterTap(h.uv[k], hexRotate(h, k, duvdx), hexRotate(h, k, duvdy));
        t.xy = hexRotate(h, k, t.xy);
        n += t * weights[k];
    }
    return n;
}

static const float kRippleVariance = 0.04; // WaterTextures.RmsSlope²: the built-in map's slope variance per layer

// The open-ocean ripples (any ocean export on): waterRipples with hex-tiling (AntiTiling), each layer faded out as its
// repeat falls under 8 pixels of `footprint` (metres per pixel), the macro variation shifting strength between the
// layers, and the slope variance the pixel cannot show (the layer's mip-averaged ripples, Toksvig) in `variance`.
float3 waterRipplesOcean(float2 xz, float2 dx, float2 dy, WaterFlow fl, float footprint, float macro, out float variance)
{
    bool hex = waterAntiTiling();
    float near = waterInvScaleNear();
    float far = waterInvScaleFar();
    float nearScale = 1.0 / near;
    float farScale = 1.0 / far;
    float aNear = smoothstep(4.0 * footprint, 8.0 * footprint, nearScale) * (1.0 + macro);
    float aFar = smoothstep(4.0 * footprint, 8.0 * footprint, farScale) * (1.0 - macro) * 0.6;

    // A layer faded out is not sampled (far away, the hex-tiled taps are most of the surface's cost).
    float3 n0 = float3(0.0, 0.0, 1.0);
    if (aNear > 0.0)
    {
        float2 origin = frame.renderOrigin.xz * near;
        float2 fraction = renderOriginUv(near);
        n0 = waterTapTiled((xz - fl.off0) * near, dx * near, dy * near, hex, origin, fraction) * fl.w0 +
             waterTapTiled((xz - fl.off1) * near, dx * near, dy * near, hex, origin, fraction) * fl.w1;
    }
    float3 n1 = float3(0.0, 0.0, 1.0);
    if (aFar > 0.0)
    {
        float2 f0 = mul(kFarRotation, xz - fl.off0 * 0.5) * far;
        float2 f1 = mul(kFarRotation, xz - fl.off1 * 0.5) * far;
        float2 fdx = mul(kFarRotation, dx) * far;
        float2 fdy = mul(kFarRotation, dy) * far;
        float2 origin = mul(kFarRotation, frame.renderOrigin.xz) * far;
        float2 fraction = waterFarOrigin(far);
        n1 = waterTapTiled(f0, fdx, fdy, hex, origin, fraction) * fl.w0 + waterTapTiled(f1, fdx, fdy, hex, origin, fraction) * fl.w1;
        n1.xy = mul(n1.xy, kFarRotation);
    }

    // Each layer's ripples are about a tenth of its repeat: what the mips average away below 4 pixels is lost slope.
    float keptNear = smoothstep(2.0 * footprint, 4.0 * footprint, nearScale * 0.1);
    float keptFar = smoothstep(2.0 * footprint, 4.0 * footprint, farScale * 0.1);
    float strength = waterNormalStrength();
    variance = kRippleVariance * strength * strength *
               ((1.0 - keptNear * keptNear) * (1.0 + macro) * (1.0 + macro) + (1.0 - keptFar * keptFar) * 0.36 * (1.0 - macro) * (1.0 - macro));
    float3 n = float3(n0.xy * aNear + n1.xy * aFar, max(n0.z * n1.z, 1e-3));
    n.xy *= strength;
    return normalize(n);
}

// The sky the water reflects along R (G8e.6, ADR 0279): the sky's radiance, or with light probes (ADR 0170) the sky only
// where the probes see it along R (widened with roughness, as lit surfaces' specular occlusion) and their bounce light
// where they do not, so water under a canopy stops mirroring the bright sky on screen-space misses; inside a reflection
// probe's box, the probe's capture (ADR 0307).
float3 waterSkyReflection(float3 P, float3 N, float3 Ng, float3 V, float3 R, float roughness)
{
    float3 sky = iblSpecular(R, roughness);
    if (probesActive())
    {
        ProbeSample p = sampleProbes(probeSamplePosition(P, Ng, V));
        float along = probeApplyStrength(probeSkyVisibilityAlong(p, R));
        float occlusion = saturate(lerp(along, probeApplyStrength(probeSkyVisibility(p, N)), saturate(roughness)));
        sky = sky * occlusion + probeBounce(p, R) * (1.0 - occlusion);
    }
    // ADR 0307: a reflection probe's capture where the water is inside one (it holds its own occlusion).
    float4 local = reflectionProbe(P, R, roughness);
    return lerp(sky, local.rgb, local.a);
}

// Specular glints of every light (GGX, F0 = 0.02), shadowed like the PBR light loop. `sunShadow` returns the first
// directional light's shadow (1 when there is none), for the scattered light and the foam.
float3 waterLights(float3 N, float3 Ngeo, float3 V, float3 worldPos, float roughness, out float sunShadow)
{
    PbrSurface s;
    s.albedo = float3(0.0);
    s.metallic = 0.0;
    s.roughness = roughness;
    s.ao = 1.0;
    s.N = N;
    float  a = roughness * roughness;
    float  a2 = a * a;
    float3 F0 = float3(kWaterF0);
    float  NdotV = max(dot(N, V), 1e-4);
    bool   shadowsOn = lights.counts.w == 0;
    float3 result = float3(0.0);
    sunShadow = 1.0;

    for (int i = 0; i < lights.counts.x; i++)
    {
        DirLight l = lights.dir[i];
        float3 L = normalize(-l.directionIntensity.xyz);
        float shadow = shadowsOn ? dirShadow(i, worldPos, Ngeo, L) : 1.0;
        shadow = lerp(1.0, shadow, l.color.w) * cloudShadow(worldPos, L); // ADR 0297
        if (i == 0)
            sunShadow = shadow;
        result += pbrLight(s, F0, a2, V, NdotV, L, l.color.xyz * l.directionIntensity.w * shadow);
    }

    for (int i = 0; i < lights.counts.y; i++)
    {
        PointLight l = lights.point[i];
        float3 toLight = l.positionRange.xyz - worldPos;
        float dist = length(toLight);
        float shadow = shadowsOn ? pointShadow(i, worldPos, Ngeo, l.positionRange.xyz, l.positionRange.w) : 1.0;
        float atten = attenuate(dist, l.positionRange.w);
        result += pbrLight(s, F0, a2, V, NdotV, toLight / max(dist, 1e-4), l.colorIntensity.xyz * l.colorIntensity.w * atten * shadow);
    }

    for (int i = 0; i < lights.counts.z; i++)
    {
        SpotLight l = lights.spot[i];
        float3 lightPos = l.positionRange.xyz;
        float3 toLight = lightPos - worldPos;
        float dist = length(toLight);
        float3 L = toLight / max(dist, 1e-4);
        float shadow = shadowsOn ? spotShadow(i, worldPos, Ngeo, L, lightPos) : 1.0;
        shadow = lerp(1.0, shadow, l.outerPad.y);
        float atten = attenuate(dist, l.positionRange.w) * spotCone(l, L);
        result += pbrLight(s, F0, a2, V, NdotV, L, l.colorInner.xyz * l.directionIntensity.w * atten * shadow);
    }

    result += clusteredLightsPbr(s, F0, a2, V, NdotV, worldPos, 1.0); // ADR 0306

    if (shadowsOn)
        result *= shadowCascadeTint(worldPos);
    return result;
}

// Light arriving at a horizontal-ish surface with normal N: the sky's diffuse light × `ao` plus the sun, shadowed.
float3 waterDiffuseLight(float3 N, float sunShadow, float ao)
{
    float3 light = iblDiffuse(N) * ao;
    if (lights.counts.x > 0)
    {
        DirLight l = lights.dir[0];
        float3 L = normalize(-l.directionIntensity.xyz);
        light += l.color.xyz * l.directionIntensity.w * saturate(dot(N, L)) * sunShadow;
    }
    return light;
}

// The two flow phases half a cycle apart (Vlachos), weighted so each is invisible while it resets: the world-XZ offsets
// of the ripple and foam lookups and their weights.
struct WaterFlow
{
    float2 off0;
    float2 off1;
    float  w0;
    float  w1;
    float2 flow; // m/s
};

WaterFlow waterFlow(float2 vertexFlow, float2 xz)
{
    float cycle = waterFlowCycle();
    float2 flow = vertexFlow * waterFlowScale() + frame.wind.xz * (frame.wind.w * waterWindDrift());
    float t = frame.clip.z / cycle + waterNoise(originToWorldXZ(xz) * 0.35);
    float p0 = frac(t);
    float p1 = frac(t + 0.5);
    WaterFlow f;
    f.w0 = 1.0 - abs(2.0 * p0 - 1.0);
    f.w1 = 1.0 - f.w0;
    f.flow = flow;
    f.off0 = flow * (p0 * cycle);
    f.off1 = flow * (p1 * cycle);
    return f;
}

// The rippled surface normal (world space) around the geometric normal Ng: a tangent frame with T along +X and B along
// -Z for an upward normal (the map's +Y).
float3 waterSurfaceNormal(float3 Ng, float2 xz, float2 dx, float2 dy, WaterFlow f)
{
    float3 T = normalize(float3(1.0, 0.0, 0.0) - Ng * Ng.x);
    float3 B = cross(Ng, T);
    float3 n = waterRipples(xz, dx, dy, f.off0, f.off1, f.w0, f.w1);
    return normalize(T * n.x + B * n.y + Ng * n.z);
}

// The lit surface: its normal and perceptual roughness.
struct WaterSurface
{
    float3 N;
    float  roughness;
};

// The surface at rest position x0 (world XZ): the rippled normal with the material's roughness, or with any ocean
// export the 12 waves' normal (include/ocean_waves.slang) under the ocean ripples, the slope variance both filtered
// away added to α² (Toksvig); a share of `surfShare` of the waves is the simulated ones', which slope by `surfSlope`; `ripples` scales the ocean's ripples. So a distant sea widens and dims its highlight instead of turning to a mirror.
WaterSurface waterSurface(float3 Ng, float2 x0, float2 dx, float2 dy, WaterFlow f, float2 surfSlope = float2(0.0), float surfShare = 0.0, float ripples = 1.0)
{
    WaterSurface s;
    float r = clamp(waterRoughness(), 0.02, 1.0);
    if (!waterOcean())
    {
        s.N = waterSurfaceNormal(Ng, x0, dx, dy, f);
        s.roughness = r;
        return s;
    }

    float footprint = max(max(length(dx), length(dy)), 1e-6); // metres per pixel
    float macro = waterMacroVariation() > 0.0 ? waterMacroVariation() * oceanMacro(x0).x : 0.0;
    float3 base = Ng;
    float variance = 0.0;
    if (waterWaveHeight() > 0.0)
    {
        OceanSum w = oceanWaves(x0, frame.clip.z, 2.0 * footprint, 4.0 * footprint, -1.0, 0.0);
        base = w.normal;
        if (any(Ng.xz != 0.0) && Ng.y > 0.2) // the waves of a river that runs downhill lie on its slope
            base = normalize(float3(base.x / base.y + Ng.x / Ng.y, 1.0, base.z / base.y + Ng.z / Ng.y));
        variance = w.variance;
    }
    if (surfShare > 0.0)
    {
        base = normalize(lerp(base, normalize(float3(-surfSlope.x, 1.0, -surfSlope.y)), surfShare));
        variance *= 1.0 - surfShare;
    }

    float rippleVariance;
    float3 T = normalize(float3(1.0, 0.0, 0.0) - base * base.x);
    float3 B = cross(base, T);
    float3 n = waterRipplesOcean(x0, dx, dy, f, footprint, macro, rippleVariance);
    s.N = normalize((T * n.x + B * n.y) * ripples + base * n.z);
    float a = r * r;
    s.roughness = min(sqrt(sqrt(a * a + variance + rippleVariance)), 1.0);
    return s;
}

// The foam threshold's mean over the built-in foam texture for a mask of i / 15 (WaterTextures.FoamCoverage; checked by
// WaterTexturesTests): the coverage a mip-averaged foam texture stands in for.
static const float kFoamCoverage[16] = { 0.0, 0.002097, 0.007776, 0.01615, 0.027227, 0.0405, 0.055849, 0.075445, 0.100328, 0.132798, 0.172147, 0.21517, 0.25761, 0.296397, 0.333329, 0.371182 };

float waterFoamCoverage(float mask)
{
    float x = saturate(mask) * 15.0;
    int i = min(int(x), 14);
    return lerp(kFoamCoverage[i], kFoamCoverage[i + 1], x - float(i));
}

// Foam coverage 0..1 for a foam mask: the flow-advected foam texture thresholded by the mask. `far` blends the ocean's
// threshold to the mask's expected coverage (waterFoam).
float waterFoamFromMask(float mask, float foamTexture, float foam0, float foam1, WaterFlow f, float far)
{
    float threshold = smoothstep(1.0 - mask, 1.35 - mask, foamTexture);
    if (waterOcean())
    {
        // Each flow phase thresholded, then cross-faded: blending the samples first narrows their spread, and the foam
        // up close came out sparser than the coverage it blends to.
        threshold = smoothstep(1.0 - mask, 1.35 - mask, foam0) * f.w0 + smoothstep(1.0 - mask, 1.35 - mask, foam1) * f.w1;
        threshold = lerp(threshold, waterFoamCoverage(mask), far);
    }
    return threshold * saturate(mask * 2.0);
}

// Layers of waterNoise from 0 to 1, each finer and turned against the one before: noise on one grid shows its straight lines.
float waterRough(float2 p)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6); // twice as fine, by 37 degrees
    float2 q = mul(turn, p) + 17.3;
    float2 r = mul(turn, q) + 17.3;
    return 0.57 * waterNoise(p) + 0.29 * waterNoise(q) + 0.14 * waterNoise(r);
}

// The foam that a Surf simulates, in bubbles and streaks: `amount` says how much of the noise shows, up to all of it, which the
// foam texture does not (kFoamCoverage). `footprint`: metres per pixel; up close the bubbles get smaller ones between them.
float surfFroth(float2 xz, float amount, float footprint)
{
    const float2x2 turn = float2x2(0.829, 0.559, -0.559, 0.829); // away from the axes of the world and of the simulation's cells
    float2 p = mul(turn, originToWorldXZ(xz));
    float wide = waterRough(p * 0.45 + 5.1);
    p += 0.9 * (float2(wide, waterNoise(p.yx * 0.8 + 9.7)) - 0.5); // bends what is left of the grid
    float bubbles = 0.65 * waterRough(p * 1.9) + 0.35 * waterNoise(mul(p, turn) * 11.0);
    float close = 1.0 - smoothstep(0.004, 0.016, footprint);
    if (close > 0.0)
        bubbles += close * (0.30 * (waterNoise(p * 27.0) - 0.5) + 0.22 * (waterNoise(mul(p, turn) * 61.0) - 0.5));
    amount *= 0.6 + 0.6 * wide; // no wave breaks evenly
    return smoothstep(1.0 - amount, 1.25 - 0.75 * amount, bubbles + 0.15);
}

static const float kFrothCycle = 0.9; // seconds

// Foam coverage 0..1: shore (shallow column, the ribbon's edges), vertex foam (rapids, plunges), fast flow and the
// ocean's surf bands mask the flow-advected foam texture.
// `surfFoam`: the foam that a Surf simulates; its `surfShare` replaces the surf bands.
float waterFoam(float column, float2 uv, float4 water, float2 xz, float2 dx, float2 dy, WaterFlow f, float surfFoam = 0.0, float surfShare = 0.0)
{
    float invFoam = waterInvFoamScale();
    float2 foamOrigin = renderOriginUv(invFoam);
    float foam0 = albedoTexture.SampleGrad(materialSampler, (xz - f.off0) * invFoam + foamOrigin, dx * invFoam, dy * invFoam).r;
    float foam1 = albedoTexture.SampleGrad(materialSampler, (xz - f.off1) * invFoam + foamOrigin, dx * invFoam, dy * invFoam).r;
    float foamTexture = foam0 * f.w0 + foam1 * f.w1;
    float shoreDistance = waterShoreFoam();
    float shore = shoreDistance > 0.0 ? 1.0 - saturate(column / shoreDistance) : 0.0;
    if (waterRibbonEdgeFoam())
    {
        float bank = 1.0 - abs(uv.x * 2.0 - 1.0); // 0 at the ribbon's edges (ponds use u = 0.5)
        shore = max(shore, shoreDistance > 0.0 ? 1.0 - saturate(bank / kFoamBand) : 0.0);
    }
    float rapids = saturate((length(water.yz) - 1.5) / 2.5) * 0.5;
    shore *= 1.0 - 0.7 * surfShare; // the simulation knows where the water is white
    float base = max(max(shore, water.w), rapids);

    // Distance-stable (ocean only): once the foam texture is mip-averaged (more than one texel per pixel), the threshold
    // blends to its expected coverage for the mask, so a reef's foam keeps its share of the surface at any distance. The
    // blend is done by 2 texels per pixel: thresholding a mip-averaged texture already loses coverage at mip 1.
    float far = 0.0;
    if (waterOcean())
    {
        uint width, height;
        albedoTexture.GetDimensions(width, height);
        float texels = max(length(dx), length(dy)) * invFoam * float(width);
        far = smoothstep(0.0, 1.0, log2(max(texels, 1.0)));
    }

    float white = 0.0;
    if (surfFoam * surfShare > 0.02)
    {
        // Phases of its own, shorter than the ripples': water that runs up the sand is fast, and pulled the foam into shards.
        float t = frame.clip.z / kFrothCycle + waterNoise(originToWorldXZ(xz) * 0.35);
        float p0 = frac(t);
        float p1 = frac(t + 0.5);
        float size = max(length(dx), length(dy));
        white = lerp(surfFroth(xz - f.flow * (p1 * kFrothCycle), surfFoam, size), surfFroth(xz - f.flow * (p0 * kFrothCycle), surfFoam, size), 1.0 - abs(2.0 * p0 - 1.0))
              * smoothstep(0.02, 0.12, surfFoam) * 0.92 * surfShare;
    }

    // Surf: bands of constant b move towards shallower water as time passes, faded out towards the surf depth. The
    // band phase's change across the pixel (derivatives taken here, outside the branch) is its footprint: once a pixel
    // spans more than a tenth of a band period, 16 stratified phases across it (a whole period at most) are averaged,
    // the foam of each and not its mask (the coverage curve is not linear), so the surf keeps its brightening far away
    // instead of aliasing into a few pixels that happen to sample a band.
    float surfDepth = waterSurfDepth();
    float phase = column / max(surfDepth, 1e-4) * waterSurfBands();
    float footprint = max(abs(ddx(phase)), abs(ddy(phase)));
    if (surfDepth > 0.0 && column < surfDepth)
    {
        float fade = (1.0 - column / surfDepth) * (1.0 - surfShare);
        float b0 = phase + frame.clip.z / oceanSurfPeriod();
        int samples = footprint < 0.1 ? 1 : 16;
        float span = min(footprint, 1.0);
        float sum = 0.0;
        for (int i = 0; i < samples; i++)
        {
            float b = frac(b0 + span * ((float(i) + 0.5) / float(samples) - 0.5));
            float band = saturate(1.0 - abs(b - 0.85) / 0.12) * fade;
            sum += waterFoamFromMask(saturate(max(base, band) * waterFoamStrength()), foamTexture, foam0, foam1, f, far);
        }
        return max(white, sum / float(samples));
    }
    return max(white, waterFoamFromMask(saturate(base * waterFoamStrength()), foamTexture, foam0, foam1, f, far));
}
