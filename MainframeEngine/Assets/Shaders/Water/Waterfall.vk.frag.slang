// WaterfallMaterial3D (ADR 0173): a fall's sheet. Paired with Water.vk.vert, whose outputs it reads as River3D's jet
// writes them: inWater.x = how far down the fall (0 lip … 1 base) + twice its width in quarters of a metre,
// length(inWater.yz) = the seconds a drop falls, inWater.w = aeration; UV.u across the sheet. Sets 0-2 as Water.vk.frag
// (the streak texture in the albedo slot, the built-in ripples in the normal slot). Straight alpha, blended
// (AlphaReactive in the main view).
#include "water.slang"
#include "fog.slang"

float3 fallFoamColor() { return material.albedo.rgb; }   // linear
float  fallOpacity() { return material.albedo.a; }
float3 fallWaterColor() { return material.emission.rgb; } // linear
float  fallAeration() { return material.emission.a; }
float  fallStreakScale() { return material.uvTransform.x; }
float  fallStreakLength() { return material.uvTransform.y; }
float  fallFlowScale() { return material.uvTransform.z; }
float  fallRoughness() { return material.uvTransform.w; }

// One layer of streaks, −0.5..0.5: `fine` a metre across, and gone where a pixel is wider than one.
float fallLayer(float2 at, float fine, float pixel, float seed)
{
    float2 p = float2(at.x * fine + seed, at.y * fine / fallStreakLength());
    return (waterNoise(p) - 0.5) * saturate(1.5 - 2.0 * pixel * fine);
}

[shader("fragment")]
float4 main(FsIn input, float4 fragCoord : SV_Position) : SV_Target0
{
    float3 P = float3(input.inBase.x, input.inWorldPos.y, input.inBase.y); // falls are not displaced: inBase = inWorldPos.xz
    float2 uv = input.inUV;
    float packed = max(input.inWater.x, 0.0);
    float whole = 2.0 * floor(packed * 0.5);
    float down = saturate(packed - whole);
    float width = max(whole * 0.125, 0.25);
    float seconds = length(input.inWater.yz);
    float aeration = saturate(input.inWater.w * fallAeration());

    // Each drop keeps its pattern from the lip to the base, so the streaks stretch as the water falls faster: a place on the
    // sheet shows what left the lip `down · seconds` ago. From lanes of a metre down to threads, each a little slower than the
    // one before, so the threads run through the lanes.
    const float fine = fallStreakScale() * 0.25;
    float since = frame.clip.z * fallFlowScale() - down * seconds;
    float2 at = float2(uv.x * width, since * 7.0);
    float pixel = max(fwidth(at.x), 1e-4);
    at.x += (waterNoise(float2(at.y * 0.11, 3.7)) - 0.5) * 0.7 * down; // the wind and the rock move the lanes
    float lanes = fallLayer(at, 0.9 * fine, pixel, 0.0) + 0.5 * fallLayer(at * float2(1.0, 0.96), 2.3 * fine, pixel, 5.3);
    float threads = fallLayer(at * float2(1.0, 0.91), 6.1 * fine, pixel, 11.9) + 0.6 * fallLayer(at * float2(1.0, 0.86), 15.0 * fine, pixel, 23.1);
    float grain = albedoTexture.SampleBias(materialSampler, float2(at.x, at.y / fallStreakLength()) * 0.6 * fine, frame.mipBias).r; // ADR 0174: mip bias under upscaling
    float streak = saturate(0.42 + 0.95 * lanes + 0.75 * threads + 0.2 * (grain - 0.3));

    // The sheet whitens as it falls (more where the streaks are), thins out between the lanes and breaks up at its edges.
    float white = saturate(aeration * (0.25 + 1.15 * streak) + down * 0.2 * streak);
    float side = min(uv.x, 1.0 - uv.x) + 0.12 * lanes;
    float edge = smoothstep(0.0, 0.1, side) * saturate(0.35 + 0.9 * streak + smoothstep(0.08, 0.2, side));
    float thin = lerp(1.0, smoothstep(0.0, 0.3, streak), 0.6 * aeration);
    float alpha = saturate(lerp(fallOpacity() * (0.65 + 0.35 * streak), 1.0, white)) * edge * thin;

    // Two-sided lighting: sky and sun (shadowed), the sun glowing through the sheet, glints on its clear water.
    float3 Ng = normalize(input.inNormal);
    float3 V = normalize(frame.cameraPosition.xyz - P);
    if (dot(Ng, V) < 0.0)
        Ng = -Ng;
    float sunShadow;
    float3 glints = waterLights(Ng, Ng, V, P, clamp(fallRoughness(), 0.02, 1.0), sunShadow);
    float3 light = waterDiffuseLight(Ng, sunShadow, 1.0);
    float3 glow = float3(0.0);
    if (lights.counts.x > 0)
    {
        DirLight sun = lights.dir[0];
        float3 L = normalize(-sun.directionIntensity.xyz);
        glow = sun.color.xyz * sun.directionIntensity.w * pow(saturate(dot(-V, L)), 4.0) * sunShadow * 0.5;
    }

    float3 water = fallWaterColor() * (light * 0.7 + glow) + glints * (1.0 - white);
    float3 foam = fallFoamColor() * (light * 0.85 + glow);
    float3 color = applyFog(lerp(water, foam * (0.72 + 0.4 * streak), white), P);
    return float4(color, alpha);
}
