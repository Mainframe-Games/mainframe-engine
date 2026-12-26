// Refracting WaterMaterial3D (ADR 0173, WaterMaterial3D.RefractionEnabled): the look of Water.vk.frag composed with
// what lies behind the surface, from the view's scene copy (set 3, include/water_scene.slang). Drawn after the opaque
// half of the scene pass with BlendMode.ColorOnlyReactive (main view: the colour replaces the pixel, the alpha marks
// TAA's reactivity) or ColorOnly (other views). Sets 0-2 as Water.vk.frag (the caustic pattern in the emission slot).
//  1. The column: the copy's depth at the pixel gives the bed straight behind the surface (foam rings and soft edges
//     from the true column, so rocks breaking the surface get foam).
//  2. Refraction: the view ray bent at the rippled surface (Snell, IOR 1.33, scaled by the strength) reaches the bed
//     after the straight path's length; its pixel is read from the copy, unless what is there lies in front of the
//     surface (a foreground object), in which case the unbent pixel is kept. Blurrier levels for deeper water.
//  3. Caustics on the bed: a generated pattern (two scrolled layers, min blend) projected along the sun onto the bed's
//     world XZ, × the bed's sun shadow, × the sunlight left after its path through the water, faded out with depth.
//  4. Beer-Lambert absorption per channel over the refracted path length, in-scattering where light is absorbed.
//  5. Reflection: screen-space against the copy's half-resolution level, falling back to the sky's radiance by the
//     reflection's confidence (faded by the material's roughness, not the ocean's filtered one); Schlick Fresnel; GGX
//     glints of every light as before.
//  6. Foam, soft edges (towards the unbent copy), fog.
#include "water.slang"
#include "water_scene.slang"
#include "surf_patch.slang"
#include "fog.slang"

static const float kWaterEta = 1.0 / 1.33;

float waterCausticsInvScale() { return waterScene.caustics.x; }
float waterCausticsStrength() { return waterScene.caustics.y; }
float waterCausticsMaxDepth() { return waterScene.caustics.z; }

// The water above a point of the bed under a surface with normal Ng. The bed behind the surface lies further along the view:
// straight down from P it is above the water where a river comes down towards the camera, and the river faded away there.
float waterAbove(float3 P, float3 bed, float3 Ng)
{
    return max(Ng.y > 0.2 ? P.y - bed.y + dot(P.xz - bed.xz, Ng.xz) / Ng.y : P.y - bed.y, 0.0);
}

// The bed's caustics: a factor on the sunlit bed's colour (1 = none).
float3 waterCaustics(float3 bed, float depthBelow, float3 normalOffset)
{
    if (waterCausticsStrength() <= 0.0 || lights.counts.x == 0 || depthBelow <= 0.0)
        return float3(1.0);
    DirLight sun = lights.dir[0];
    float3 L = normalize(-sun.directionIntensity.xyz); // towards the sun
    if (L.y <= 0.05)
        return float3(1.0);
    float fade = (1.0 - smoothstep(0.6, 1.0, depthBelow / max(waterCausticsMaxDepth(), 1e-3))) * smoothstep(0.0, 0.08, depthBelow);
    if (fade <= 0.0)
        return float3(1.0);

    // Where the sunbeam reaching this bed point entered the water, and the surface's ripples bend it there.
    float2 entry = bed.xz + L.xz * (depthBelow / L.y) + normalOffset.xz * depthBelow;
    float inv = waterCausticsInvScale();
    float time = frame.clip.z;
    float2 uv0 = entry * inv + renderOriginUv(inv) + float2(0.031, 0.017) * time;
    float2 uv1 = mul(kFarRotation, entry) * (inv * 1.37) + waterFarOrigin(inv * 1.37) - float2(0.023, 0.029) * time;
    float a = emissionTexture.SampleLevel(materialSampler, uv0, 0.0).r;
    float b = emissionTexture.SampleLevel(materialSampler, uv1, 0.0).r;
    float pattern = min(a, b) * 2.5;

    bool shadowsOn = lights.counts.w == 0;
    float shadow = shadowsOn ? dirShadow(0, bed, float3(0.0, 1.0, 0.0), L) : 1.0;
    shadow = lerp(1.0, shadow, sun.color.w) * cloudShadow(bed, L); // ADR 0297
    float3 sunThrough = exp(-waterAbsorption() * (depthBelow / L.y));
    return 1.0 + waterCausticsStrength() * pattern * shadow * fade * sunThrough;
}

[shader("fragment")]
float4 main(FsIn input, float4 fragCoord : SV_Position) : SV_Target0
{
    float3 P = input.inWorldPos;
    float2 xz = waterOcean() ? input.inBase : P.xz; // the rest position: the wave normals and ripples ride the waves
    float2 dx = materialGrad(ddx(xz)); // texture gradients (ADR 0174: mip bias under upscaling)
    float2 dy = materialGrad(ddy(xz));

    // An ocean draws the simulated water of a Surf where there is one (ADR 0449).
    SurfSample surf = surfAt(xz);
    if (!waterOcean())
        surf.share = 0.0;
    bool beach = waterOcean() && waterScene.surfGrid.w > 0.0; // also beside the simulation, so its sides do not show
    if (surfIsDry(surf, xz))
        discard;

    WaterFlow f = waterFlow(input.inWater.yz + surf.flow * surf.share, xz);
    float3 Ng = normalize(input.inNormal);
    float thin = surf.share * (1.0 - smoothstep(0.03, 0.35, surf.depth)); // water that runs up the sand has neither ripples nor caustics
    WaterSurface surface = waterSurface(Ng, xz, dx, dy, f, surf.slope, surf.share, 1.0 - 0.85 * thin);
    float3 N = surface.N;

    float3 V = normalize(frame.cameraPosition.xyz - P);
    // Waves at a beach are steep: a ripple on one turned away from the camera would mirror what is under the water, in black.
    // The foot of a breaking one would mirror the sky all at once, as a flat patch: it is seen the less flat the steeper the wave is.
    if (beach)
    {
        float least = lerp(0.08, 0.32, surf.share * smoothstep(0.05, 0.5, length(surf.slope)));
        float facing = dot(N, V);
        N = normalize(N + V * (0.5 * (least - facing + sqrt((least - facing) * (least - facing) + 0.004))));
    }
    float NdotV = max(dot(N, V), 1e-4);
    float roughness = surface.roughness;
    float F = kWaterF0 + (1.0 - kWaterF0) * pow(1.0 - NdotV, 5.0);
    float sunShadow;
    float3 glints = waterLights(N, Ng, V, P, roughness, sunShadow) * (1.0 - waterScene.extra.w);

    // 1. The bed straight behind the surface.
    int2 pixel = int2(fragCoord.xy);
    float2 uv = fragCoord.xy * frame.viewport.zw;
    float3 viewP = mul(float4(P, 1.0), frame.view).xyz;
    float surfaceZ = -viewP.z;
    float4 behind = sceneCopy.Load(int3(pixel, 0));
    float behindZ = sceneDepthAt(pixel, 0);
    float3 straightBed = sceneWorldPosition(sceneViewPosition(uv, behindZ));
    float column = waterAbove(P, straightBed, Ng);
    // Seen low over a bed that falls away, the straight ray misses the ground under the water, which drew the edge of the shallows as a
    // line. Near a beach the depth is known: coarsely from the terrain, and from the simulation.
    if (beach)
    {
        float2 ground = surfGround(xz);
        column = lerp(column, min(column, max(-ground.x, 0.0)), ground.y);
    }
    column = lerp(column, min(column, max(surf.depth, 0.0)), surf.share);
    float straightPath = max(distance(P, straightBed), 0.0);

    // 2. Refraction.
    float3 bent = refract(-V, N, kWaterEta);
    float3 direction = normalize(lerp(-V, bent, waterScene.refraction.x));
    // The bent lookup stays on screen: clamped to the edge, lookups past it all read the edge row and smeared into
    // vertical streaks along the bottom of the screen. The offset is shortened to end inside the screen, and fades out
    // over the last 8 % towards each edge (the straight bed there). Near the camera a ripple's bend covers a large part
    // of the screen and stretched the bed into bands: the offset is capped at 2.5 % of the screen height.
    // At a beach the ray ends where it meets a bed as deep as the straight one: with the straight path's length, seen at a low
    // angle, it went far below the bed and came out before the surface, which drew a second shoreline.
    float bentPath = beach ? min(straightPath, column / max(-direction.y, 0.05)) : straightPath;
    float2 offset = sceneUv(mul(float4(P + direction * min(bentPath, 8.0), 1.0), frame.view).xyz) - uv;
    float2 aspect = float2(frame.viewport.x * frame.viewport.w, 1.0);
    float reach = length(offset * aspect);
    offset *= min(1.0, 0.025 / max(reach, 1e-5));
    // Seen low, the bed that still water shows at a pixel lies well below it on the screen, where the straight ray passes over the bed's
    // farther edge: that edge showed as a line in the water. So a beach's lookup starts from there, and only the ripples' part is capped.
    if (beach)
    {
        float3 calm = normalize(lerp(-V, refract(-V, float3(0.0, 1.0, 0.0), kWaterEta), waterScene.refraction.x));
        float calmPath = min(straightPath, column / max(-calm.y, 0.05));
        float2 calmUv = sceneUv(mul(float4(P + calm * calmPath, 1.0), frame.view).xyz);
        float2 ripple = sceneUv(mul(float4(P + direction * min(bentPath, 8.0), 1.0), frame.view).xyz) -
                        sceneUv(mul(float4(P + calm * min(calmPath, 8.0), 1.0), frame.view).xyz);
        offset = calmUv - uv + ripple * min(1.0, 0.025 / max(length(ripple * aspect), 1e-5));
    }
    float2 room = select(offset > 0.0, 1.0 - uv, uv);
    float2 fit = saturate(room / max(abs(offset), 1e-5));
    float2 edgeDistance = min(uv, 1.0 - uv);
    if (beach) // each way by its own edge: the sides of the screen would else lose the way down to the bed
        offset *= fit * saturate(edgeDistance / 0.08);
    else
        offset *= min(fit.x, fit.y) * saturate(min(edgeDistance.x, edgeDistance.y) / 0.08);
    float2 bentUv = saturate(uv + offset);
    int2 size = int2(frame.viewport.xy);
    int2 bentPixel = clamp(int2(bentUv * float2(size)), int2(0), size - 1);
    float bentZ = sceneDepthAt(bentPixel, 0);
    bool sand = false;
    bool lost = false; // nothing on the screen shows this bed
    // Far away the lookup passes over the bed too, where a wave stands before it: what it finds is then deeper than the bed can be.
    bool past = beach && P.y - sceneWorldPosition(sceneViewPosition(bentUv, bentZ)).y > column + 0.6;
    if (bentZ < surfaceZ + 0.02 || past)
    {
        // Something stands in front of the bed: at a beach its own dry sand, or what floats. The ground nearest below that on the screen is
        // the same sand, so it shows the bed, where the straight ray would pass over it into the dark. Elsewhere the bed straight behind.
        float below = 0.0;
        for (int i = 0; beach && i < 6 && !sand; i++)
        {
            float2 lower = float2(bentUv.x, bentUv.y + below);
            below = below * 1.6 + 0.01;
            if (lower.y >= 1.0)
                break;
            float lowerZ = sceneDepthAt(int2(lower * float2(size)), 0);
            float3 front = sceneWorldPosition(sceneViewPosition(lower, lowerZ));
            float2 ground = surfGround(front.xz);
            sand = ground.y >= 1.0 && abs(front.y - waterScene.ssr.y - ground.x) < 0.3;
            if (sand)
                bentUv = lower;
        }

        if (!sand)
        {
            bentUv = uv;
            bentZ = behindZ;
            lost = beach && P.y - straightBed.y > column + 0.6;
        }
    }

    float3 bed = sand ? P + direction * bentPath : sceneWorldPosition(sceneViewPosition(bentUv, bentZ));
    float path = max(distance(P, bed), 0.0);
    if (beach && !lost) // the water hides a bed that was not found, or the dark behind it would show
        path = min(path, bentPath);
    float depthBelow = sand ? column : waterAbove(P, bed, Ng);
    float blur = waterScene.refraction.y * waterScene.refraction.z * saturate(path / 2.0);
    float3 refracted = sceneCopy.SampleLevel(bentUv, blur).rgb;

    // 3. Caustics.
    refracted *= lerp(waterCaustics(bed, depthBelow, N - Ng), float3(1.0), thin);

    // 4. The water body along the refracted path.
    float scatterAo = ambientOcclusionAt(fragCoord);
    float3 transmittance = exp(-waterAbsorption() * path);
    float3 scatter = waterScatterColor() * waterScatterStrength() * waterDiffuseLight(float3(0.0, 1.0, 0.0), sunShadow, scatterAo) *
                     (1.0 - transmittance);
    float3 body = refracted * transmittance + scatter;
    // The light that comes through a standing wave's front.
    float front = surf.share * smoothstep(0.1, 0.8, length(surf.slope));
    body += front * waterScatterColor() * waterDiffuseLight(float3(0.0, 1.0, 0.0), sunShadow, scatterAo) * 0.5;

    // 5. Reflection: the scene where the screen-space ray finds it, the sky's radiance elsewhere.
    float3 R = reflect(-V, N);
    R.y = abs(R.y); // ripples never reflect the ground below the horizon
    float2 brdf = iblBrdf(NdotV, roughness);
    float3 reflected = waterSkyReflection(P, N, Ng, V, R, roughness); // ADR 0279: the probes' sky on SSR misses
    if (waterScene.caustics.w > 0.0)
    {
        float3 sceneR = R;
        if (waterScene.extra.z > 0.0)
        {
            // ReflectionRipple under 1: ripples scatter the rays to a far shore into speckles, so they bend them less.
            sceneR = reflect(-V, normalize(lerp(N, Ng, waterScene.extra.z)));
            sceneR.y = abs(sceneR.y);
        }

        float3 viewR = normalize(mul(float4(sceneR, 0.0), frame.view).xyz);
        // Faded by the material's roughness, blurred by the lit one (issue #298).
        float4 ssr = sceneReflection(viewP, viewR, roughness, clamp(waterRoughness(), 0.02, 1.0), fragCoord.xy);
        reflected = lerp(reflected, ssr.rgb, ssr.a);
    }

    float3 reflection = reflected * (kWaterF0 * brdf.x + brdf.y) * waterReflectionStrength();
    float3 color = body * (1.0 - F) + reflection + glints;

    // 6. Foam from the true column (rings where rocks break the surface), soft edges towards the unbent bed, fog.
    float foam = waterFoam(column, input.inUV, input.inWater, xz, dx, dy, f, surf.foam, surf.share);
    float3 foamColor = 0.85 * waterDiffuseLight(Ng, sunShadow, 1.0);
    color = lerp(color, foamColor, foam);
    color = applyFog(color, P);
    float softEdge = waterSoftEdge();
    float edge = softEdge > 0.0 ? smoothstep(0.0, softEdge, column) : 1.0;
    edge = max(edge, foam * surf.share * smoothstep(0.0, 0.04, surf.depth)); // foam that is left on thin water
    color = lerp(behind.rgb, color, edge);
    return float4(color, waterScene.extra.x * edge);
}
