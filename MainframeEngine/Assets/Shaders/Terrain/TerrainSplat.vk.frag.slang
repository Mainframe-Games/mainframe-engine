// TerrainSplatMaterial3D (ADR 0156): set 0 frame + lights + sky lighting, set 1 shadows, set 2 the terrain splat set
// (TerrainSplatGpu in C#, MeshRenderer's second pipeline layout). Vertex shader: Mesh/Mesh.vk.vert (UV = terrain UV,
// which is the splat maps' UV on Terrain3D chunks). Linear HDR output, PBR, fogged.
//
// Fragment-stage budget (≤ 16 sampled images and ≤ 16 samplers per stage, ≤ 4 sets; ImageBasedLightingTests): set 0's
// and set 1's images and samplers, and this set's 2 samplers + 4 images (three layer arrays and one weight-map array:
// the two or three splat maps are its layers, so twelve layers cost no extra image).
//
// Per fragment: the four strongest of the (up to twelve) splat weights (two in the far band) → each layer sampled planar (world
// XZ, hex-tiled in the near band) and/or triplanar on slopes → height-blended weights → albedo × tint, whiteout-blended
// normals, ORM → macro variation → the instance's decals (decals.slang, G6.5) → shadeLightsPbr → applyFog. Every texture
// lookup uses SampleGrad with gradients taken at the top, so the dynamic branches (skipped layers, bands, slopes) keep mip
// selection defined.
#include "frame.slang"
#include "shadows.slang"
#include "lights.slang"
#include "fog.slang"
#include "decals.slang"
#include "hex_tiling.slang"
#include "surf_cells.slang"

static const int kMaxLayers = 12;

// TerrainSplatParams in C# (std140, 432 bytes).
struct TerrainSplatParams
{
    float4 layers[12]; // x = 1 / tiling (repeats per metre), y = height blend contrast, z = normal scale, w = porosity
    float4 tints[12];  // rgb = linear tint, w = how much of the ground map's colour the layer takes
    float4 bands;     // x = detail distance, y = far distance, z = 1 / far tiling scale, w = macro strength
    float4 slope;     // x = cos(triplanar start), y = cos(triplanar end), z = 1 / macro scale (m), w = layer count
    float4 options;   // x = hex-tiling on (1/0), y = height from heightLayers.r (1) or albedo.a (0), z = the highest porosity of a layer
};

[[vk::binding(0, 2)]] ConstantBuffer<TerrainSplatParams> splat;
[[vk::binding(1, 2)]] SamplerState layerSampler;   // linear, repeat, anisotropic, mipmapped
[[vk::binding(2, 2)]] SamplerState mapSampler;     // linear, clamp
[[vk::binding(3, 2)]] Texture2DArray albedoLayers; // sRGB rgb
[[vk::binding(4, 2)]] Texture2DArray normalLayers; // linear, OpenGL convention
[[vk::binding(5, 2)]] Texture2DArray ormLayers;    // linear: R = occlusion, G = roughness, B = metallic
[[vk::binding(6, 2)]] Texture2DArray weightMaps;  // layer 0: layers 0–3, 1: 4–7, 2 (only when the terrain has it): 8–11; 3 (likewise): the ground map
[[vk::binding(7, 2)]] Texture2DArray heightLayers; // R = height (BC4); RGBA8 arrays bind the albedo (options.y = 0: its alpha)
[[vk::binding(8, 2)]] StructuredBuffer<uint4> surfCells; // the simulated water over the ground (ADR 0449); read only when surf.grid says there is one
[[vk::binding(9, 2)]] StructuredBuffer<float> surfTracks;     // the tracks in its sand (Assets/Surf/tracks.comp.slang), read when surf.sea.w > 0
[[vk::binding(10, 2)]] StructuredBuffer<float> surfTracksToo; // likewise, when it is < 0

// MeshRenderer.SurfPush in C# (48 bytes at offset 0): the Surf in the ocean of this world.
struct SurfPush
{
    float4 patch; // SurfPatch.Place
    float4 grid;  // SurfPatch.Grid; w = 1 where there is a beach
    float4 sea;   // x = the still sea's height relative to the render origin, yzw = SurfPatch.Tracks
};

[[vk::push_constant]] ConstantBuffer<SurfPush> surf;

struct FsIn
{
    [[vk::location(0)]] float3 inWorldPos;
    [[vk::location(1)]] float3 inNormal;
    [[vk::location(2)]] float2 inUV;
    [[vk::location(3)]] float4 inColor; // white from Mesh.vk.vert; multiplies the albedo
    [[vk::location(4)]] nointerpolation uint inDecalMask; // G6.5
};

// One layer's lookup: albedo (a = height), the normal map in its UV frame (x along +u, y along +v, z out) and ORM.
struct LayerTexel
{
    float4 albedo;
    float3 n;
    float3 orm;
};

// One layer's contribution in world space.
struct LayerSample
{
    float4 albedo;
    float3 N;
    float3 orm;
    float porosity;
};

// ── Hashes and noise ──────────────────────────────────────────────────────────────────────────────────────────────

float valueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = p - i;
    float2 u = f * f * (3.0 - 2.0 * f);
    int2 c = int2(i);
    float a = hash3(c).x;
    float b = hash3(c + int2(1, 0)).x;
    float d = hash3(c + int2(0, 1)).x;
    float e = hash3(c + int2(1, 1)).x;
    return lerp(lerp(a, b, u.x), lerp(d, e, u.x), u.y);
}

// ── Texture lookups ───────────────────────────────────────────────────────────────────────────────────────────────

LayerTexel fetchLayer(int layer, float2 uv, float2 dx, float2 dy)
{
    float3 at = float3(uv, float(layer));
    LayerTexel t;
    t.albedo = albedoLayers.SampleGrad(layerSampler, at, dx, dy);
    if (splat.options.y > 0.5)
        t.albedo.a = heightLayers.SampleGrad(layerSampler, at, dx, dy).r;
    float3 n = unpackNormal(normalLayers.SampleGrad(layerSampler, at, dx, dy));
    n.y = -n.y; // OpenGL green points up the image, towards −v (Vulkan UV): flip into the UV frame
    n.xy *= splat.layers[layer].z;
    t.n = n;
    t.orm = ormLayers.SampleGrad(layerSampler, at, dx, dy).rgb;
    return t;
}

// Hex-tiling (include/hex_tiling.slang): three rotated, offset lookups blended by sharpened barycentric weights and
// the samples' luminance. Normals are rotated back into the UV frame.
// `origin` and `fraction`: the render origin's UV, whole and modulo 1.
LayerTexel fetchLayerHex(int layer, float2 uv, float2 dx, float2 dy, float2 origin, float2 fraction)
{
    HexTiling h = hexTiling(uv, origin, fraction);
    LayerTexel texel[3];
    float3 luminance;
    for (int k = 0; k < 3; k++)
    {
        texel[k] = fetchLayer(layer, h.uv[k], hexRotate(h, k, dx), hexRotate(h, k, dy));
        texel[k].n.xy = hexUnrotate(h, k, texel[k].n.xy); // back into the unrotated UV frame
        luminance[k] = dot(texel[k].albedo.rgb, float3(0.2126, 0.7152, 0.0722));
    }

    float3 weights = hexWeights(h, luminance);
    LayerTexel r;
    r.albedo = texel[0].albedo * weights.x + texel[1].albedo * weights.y + texel[2].albedo * weights.z;
    r.n = texel[0].n * weights.x + texel[1].n * weights.y + texel[2].n * weights.z;
    r.orm = texel[0].orm * weights.x + texel[1].orm * weights.y + texel[2].orm * weights.z;
    return r;
}

// Whiteout blend of a UV-frame normal over the geometric normal, for a projection with UV axes ua, va and outward axis
// na (Golus, "Normal Mapping for a Triplanar Shader"): the map's slopes add to the surface's own.
float3 whiteout(float3 n, float3 Ngeo, float3 ua, float3 va, float3 na)
{
    float3 local = float3(dot(Ngeo, ua), dot(Ngeo, va), dot(Ngeo, na));
    float3 b = float3(n.xy + local.xy, abs(n.z) * local.z);
    return ua * b.x + va * b.y + na * b.z;
}

LayerSample toWorld(LayerTexel t, float3 Ngeo, float3 ua, float3 va, float3 na)
{
    LayerSample s;
    s.albedo = t.albedo;
    s.N = whiteout(t.n, Ngeo, ua, va, na);
    s.orm = t.orm;
    s.porosity = 0.0;
    return s;
}

// One projection of a layer: UV = (P·ua, P·va) × tiling.
LayerSample sampleProjection(int layer, float3 P, float3 dPdx, float3 dPdy, float tiling, float3 Ngeo,
                             float3 ua, float3 va, float3 na, bool hex)
{
    float2 uv = float2(dot(P, ua), dot(P, va)) * tiling;
    float2 dx = float2(dot(dPdx, ua), dot(dPdx, va)) * tiling;
    float2 dy = float2(dot(dPdy, ua), dot(dPdy, va)) * tiling;
    // The texture stays with the world, not with the render origin (frame.slang).
    float2 fraction = float2(renderOriginTurns(ua.xz * tiling), renderOriginTurns(va.xz * tiling));
    LayerTexel t;
    if (hex)
        t = fetchLayerHex(layer, uv, dx, dy, float2(dot(frame.renderOrigin.xyz, ua), dot(frame.renderOrigin.xyz, va)) * tiling, fraction);
    else
        t = fetchLayer(layer, uv + fraction, dx, dy);
    return toWorld(t, Ngeo, ua, va, na);
}

LayerSample mixSamples(LayerSample a, LayerSample b, float t)
{
    LayerSample r;
    r.albedo = lerp(a.albedo, b.albedo, t);
    r.N = lerp(a.N, b.N, t);
    r.orm = lerp(a.orm, b.orm, t);
    r.porosity = lerp(a.porosity, b.porosity, t);
    return r;
}

// A layer at a point: planar (world XZ, optionally hex-tiled) below the triplanar slope, triplanar (plain lookups)
// above it, both blended in between.
LayerSample sampleLayer(int layer, float3 P, float3 dPdx, float3 dPdy, float tiling, float3 Ngeo, float triplanar, bool hex)
{
    float3 ny = float3(0.0, Ngeo.y < 0.0 ? -1.0 : 1.0, 0.0);
    LayerSample planar;
    if (triplanar < 1.0)
        planar = sampleProjection(layer, P, dPdx, dPdy, tiling, Ngeo, float3(1, 0, 0), float3(0, 0, 1), ny, hex);
    if (triplanar <= 0.0)
        return planar;

    float3 blend = pow(abs(Ngeo), float3(4.0));
    blend /= max(blend.x + blend.y + blend.z, 1e-6);
    float3 nx = float3(Ngeo.x < 0.0 ? -1.0 : 1.0, 0.0, 0.0);
    float3 nz = float3(0.0, 0.0, Ngeo.z < 0.0 ? -1.0 : 1.0);
    // Side projections keep the image upright (v down the world's −Y).
    LayerSample x = sampleProjection(layer, P, dPdx, dPdy, tiling, Ngeo, float3(0, 0, 1), float3(0, -1, 0), nx, false);
    LayerSample y = sampleProjection(layer, P, dPdx, dPdy, tiling, Ngeo, float3(1, 0, 0), float3(0, 0, 1), ny, false);
    LayerSample z = sampleProjection(layer, P, dPdx, dPdy, tiling, Ngeo, float3(1, 0, 0), float3(0, -1, 0), nz, false);
    LayerSample tri;
    tri.albedo = x.albedo * blend.x + y.albedo * blend.y + z.albedo * blend.z;
    tri.N = x.N * blend.x + y.N * blend.y + z.N * blend.z;
    tri.porosity = 0.0;
    tri.orm = x.orm * blend.x + y.orm * blend.y + z.orm * blend.z;
    return triplanar >= 1.0 ? tri : mixSamples(planar, tri, triplanar);
}

// ── Layer selection and blending ──────────────────────────────────────────────────────────────────────────────────

// The `count` strongest weights (indices into w, descending; ties keep the lower layer) and their sum.
float selectStrongest(float w[kMaxLayers], int count, out int index[4], out float weight[4])
{
    uint taken = 0u;
    float sum = 0.0;
    for (int k = 0; k < 4; k++)
    {
        index[k] = 0;
        weight[k] = 0.0;
        if (k >= count)
            continue;
        int best = -1;
        float bestWeight = 0.0;
        for (int l = 0; l < kMaxLayers; l++)
        {
            if ((taken & (1u << uint(l))) == 0u && w[l] > bestWeight)
            {
                best = l;
                bestWeight = w[l];
            }
        }
        if (best < 0)
            continue;
        taken |= 1u << uint(best);
        index[k] = best;
        weight[k] = bestWeight;
        sum += bestWeight;
    }
    return sum;
}

// The blended surface of one distance band: up to `count` layers, height-blended.
LayerSample shadeBand(float w[kMaxLayers], int count, float3 P, float3 dPdx, float3 dPdy, float3 Ngeo, float triplanar,
                      float tilingScale, bool hex, float3 ground)
{
    int index[4];
    float weight[4];
    float sum = selectStrongest(w, count, index, weight);
    if (sum <= 1e-4)
    {
        index[0] = 0; // no paint at all: layer 0
        weight[0] = 1.0;
        sum = 1.0;
    }

    LayerSample samples[4];
    float height[4];
    float best = -1e9;
    for (int k = 0; k < 4; k++)
    {
        weight[k] /= sum;
        height[k] = 0.0;
        if (weight[k] <= 1e-3)
        {
            weight[k] = 0.0;
            continue;
        }
        int layer = index[k];
        samples[k] = sampleLayer(layer, P, dPdx, dPdy, splat.layers[layer].x * tilingScale, Ngeo, triplanar, hex);
        height[k] = samples[k].albedo.a + weight[k];
        best = max(best, height[k]);
    }

    // Height blending: a layer survives where its height + weight comes within its contrast of the highest.
    float total = 0.0;
    for (int k = 0; k < 4; k++)
    {
        if (weight[k] <= 0.0)
            continue;
        float contrast = max(splat.layers[index[k]].y, 1e-3);
        weight[k] = max(height[k] - (best - contrast), 0.0);
        total += weight[k];
    }

    LayerSample r;
    r.albedo = float4(0.0);
    r.N = float3(0.0);
    r.orm = float3(0.0);
    r.porosity = 0.0;
    for (int k = 0; k < 4; k++)
    {
        if (weight[k] <= 0.0)
            continue;
        float b = weight[k] / max(total, 1e-6);
        r.albedo += float4(samples[k].albedo.rgb * splat.tints[index[k]].rgb * lerp(float3(1.0), ground, splat.tints[index[k]].w), samples[k].albedo.a) * b;
        r.N += samples[k].N * b;
        r.orm += samples[k].orm * b;
        r.porosity += splat.layers[index[k]].w * b;
    }
    return r;
}

// ── Wet ground ────────────────────────────────────────────────────────────────────────────────────────────────────

// Layers of noise from 0 to 1, each finer and turned against the one before, so no grid shows.
float roughNoise(float2 p)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6);
    float2 q = mul(turn, p) + 17.3;
    return 0.57 * valueNoise(p) + 0.29 * valueNoise(q) + 0.14 * valueNoise(mul(turn, q) + 17.3);
}

static const float kRunUp = 0.45; // metres above the still sea that waves reach where they are not simulated

// How wet the ground at P is (x), and how much of a film of water lies on it (y), which mirrors the sky for a few seconds. What a wave of the
// simulation has reached dries from there; close above the sea the ground draws water up and stays damp.
float2 groundWetness(float3 P)
{
    float above = P.y - surf.sea.x;
    // Turned away from the axes, for the coarsest noise would show its grid in the edge.
    float2 xz = mul(float2x2(0.829, 0.559, -0.559, 0.829), originToWorldXZ(P.xz));
    // The edge runs unevenly through the sand, and around it the damp creeps on a little.
    float2 astray = (float2(roughNoise(xz * 1.7), roughNoise(xz * 1.7 + 23.0)) - 0.5) * 0.7
                  + (float2(valueNoise(xz * 9.0), valueNoise(xz * 9.0 + 41.0)) - 0.5) * 0.05;
    float wide = roughNoise(xz * 0.35);
    SurfSample s = surfSample(surfCells, surf.patch, surf.grid, P.xz + astray);
    float reach = kRunUp * (0.6 + 0.8 * wide);
    float lately = lerp(0.8 * (1.0 - smoothstep(0.3 * reach, reach, above)), s.wet, s.share);
    float dampTo = 0.1 + 0.08 * (wide - 0.5);
    float damp = 0.6 * (1.0 - smoothstep(dampTo - 0.08, dampTo + 0.08, above));
    float drying = 0.3 * roughNoise(xz * 0.9 + 11.0); // in patches
    float wet = smoothstep(0.02 + drying, 0.75 + drying, lately + 0.12 * (valueNoise(xz * 23.0) - 0.5) * lately);
    return float2(max(wet, damp), smoothstep(0.6, 1.0, lately));
}

// ── Tracks ────────────────────────────────────────────────────────────────────────────────────────────────────────

static const int kTrackCells = 2048;     // SurfTracks.Cells
static const int kTracksPerMetre = 64;   // SurfTracks.PerMetre

float trackAt(int2 cell)
{
    cell &= kTrackCells - 1;
    int at = cell.y * kTrackCells + cell.x;
    return surf.sea.w > 0.0 ? surfTracks[at] : surfTracksToo[at];
}

// The height of the tracks at P (x) and their slope along world X and Z (yz), smooth over the nine cells around it (a quadratic B-spline).
// `width`: metres that a pixel covers there; what is finer fades out.
float3 trackRelief(float3 P, float width)
{
    float2 at = P.xz * float(kTracksPerMetre) + surf.sea.yz;
    float2 inside = 0.5 * float(kTrackCells) - abs(at - 0.5 * float(kTrackCells));
    float share = saturate(min(inside.x, inside.y) / float(2 * kTracksPerMetre) - 0.05) * (1.0 - smoothstep(0.03, 0.12, width));
    if (share <= 0.0)
        return float3(0.0);
    int metres = int(abs(surf.sea.w)) - 1;
    int row = kTrackCells / kTracksPerMetre;
    int2 cell = int2(floor(at));
    float2 f = at - float2(cell);
    cell += int2(metres % row, metres / row) * kTracksPerMetre;
    float2 weight[3] = { 0.5 * (1.0 - f) * (1.0 - f), 0.5 + f * (1.0 - f), 0.5 * f * f };
    float2 change[3] = { f - 1.0, 1.0 - 2.0 * f, f };
    float3 sum = float3(0.0);
    for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
            sum += trackAt(cell + int2(x - 1, y - 1)) * float3(weight[x].x * weight[y].y, change[x].x * weight[y].y, weight[x].x * change[y].y);
    return share * float3(sum.x, sum.yz * float(kTracksPerMetre));
}

[shader("fragment")]
float4 main(FsIn input, float4 fragCoord : SV_Position) : SV_Target0
{
    float3 P = input.inWorldPos;
    float3 dPdx = materialGrad3(ddx(P)); // texture gradients only; ADR 0174: the output resolution's mip under upscaling
    float3 dPdy = materialGrad3(ddy(P));
    float3 Ngeo = normalize(input.inNormal);

    // Splat weights: bilinear between cell centres (unmipmapped maps). The third map only for materials past eight
    // layers on terrains that have it (a two-map array would clamp layer 2 to layer 1).
    float4 w0 = weightMaps.SampleLevel(mapSampler, float3(input.inUV, 0.0), 0.0);
    float4 w1 = weightMaps.SampleLevel(mapSampler, float3(input.inUV, 1.0), 0.0);
    float4 w2 = float4(0.0);
    int layerCount = int(splat.slope.w);
    uint mapWidth, mapHeight, maps;
    weightMaps.GetDimensions(mapWidth, mapHeight, maps);
    if (layerCount > 8 && maps > 2u)
        w2 = weightMaps.SampleLevel(mapSampler, float3(input.inUV, 2.0), 0.0);

    // The ground map: rgb multiplies the colour of the layers (128 of 255 is 1), a = how wet the ground is.
    float3 ground = float3(1.0);
    float wet = 0.0;
    if (maps > 3u)
    {
        float4 look = weightMaps.SampleLevel(mapSampler, float3(input.inUV, 3.0), 0.0);
        ground = look.rgb * (255.0 / 128.0);
        wet = look.a;
    }

    float w[kMaxLayers] = { w0.r, w0.g, w0.b, w0.a, w1.r, w1.g, w1.b, w1.a, w2.r, w2.g, w2.b, w2.a };
    for (int l = 0; l < kMaxLayers; l++)
        if (l >= layerCount)
            w[l] = 0.0;

    // Slope: 0 below the triplanar start angle, 1 past the end angle (cosines of the angle from vertical).
    float triplanar = saturate((splat.slope.x - Ngeo.y) / max(splat.slope.x - splat.slope.y, 1e-4));

    float dist = length(lights.cameraPosition.xyz - P);
    float far = saturate((dist - splat.bands.x) / max(splat.bands.y - splat.bands.x, 1e-3));
    bool hex = splat.options.x > 0.5;

    LayerSample surface;
    if (far < 1.0)
        surface = shadeBand(w, 4, P, dPdx, dPdy, Ngeo, triplanar, 1.0, hex, ground);
    if (far > 0.0)
    {
        LayerSample distant = shadeBand(w, 2, P, dPdx, dPdy, Ngeo, triplanar, splat.bands.z, false, ground);
        surface = far >= 1.0 ? distant : mixSamples(surface, distant, far);
    }

    // Macro variation: two octaves of value noise vary brightness (and warmth, a little) over tens of metres.
    float macroStrength = splat.bands.w;
    float3 albedo = surface.albedo.rgb * input.inColor.rgb;
    if (macroStrength > 0.0)
    {
        float2 q = originToWorldXZ(P.xz) * splat.slope.z;
        float noise = valueNoise(q) * 0.65 + valueNoise(q * 3.7 + 17.3) * 0.35;
        float m = (noise - 0.5) * 2.0 * macroStrength;
        albedo *= max(float3(1.0) + m * float3(1.0, 0.9, 0.7), float3(0.0));
    }

    float3 N = surface.N;
    float len = length(N);
    N = len > 1e-5 ? N / len : Ngeo;

    // Wet ground is darker than dry ground, and smoother. The ground map makes it damp, not a mirror, which turns white towards a low sun
    // (TerrainGroundMap in C# has the same numbers); sand that a wave has just left shines.
    float3 orm = saturate(surface.orm);
    orm.y = lerp(orm.y, min(orm.y, 0.85), wet);
    if (surf.grid.w > 0.0 && splat.options.z > 0.0 && P.y - surf.sea.x < 4.0 && surface.porosity > 0.0)
    {
        float2 wetness = groundWetness(P) * surface.porosity;
        wet = max(wet, wetness.x);
        orm.y = lerp(lerp(orm.y, min(orm.y, 0.55), wetness.x), min(orm.y, 0.3), wetness.y);
        N = normalize(lerp(N, Ngeo, max(0.6 * wetness.x, 0.9 * wetness.y)));
    }
    albedo *= lerp(float3(1.0), float3(0.57, 0.52, 0.50), wet);

    if (surf.sea.w != 0.0 && surface.porosity > 0.0)
    {
        float3 track = trackRelief(P, max(length(dPdx.xz), length(dPdy.xz))) * surface.porosity;
        // Not as steep as it is: the sunlit sand around a dent lights its dark side, which nothing here works out.
        float2 slope = track.yz / (1.0 + 1.5 * length(track.yz));
        N = normalize(N - float3(slope.x, 0.0, slope.y) * Ngeo.y);
        albedo *= 1.0 - 0.45 * saturate(-track.x / 0.05); // less light reaches the bottom of a dent
    }

    // G6.5: the decals over this chunk (tracks, scorch marks), before lighting.
    DecalSurface decal;
    decal.albedo = albedo;
    decal.N = N;
    decal.orm = orm;
    decal.emission = float3(0.0);
    if (input.inDecalMask != 0u)
        applyDecals(input.inDecalMask, P, dPdx, dPdy, Ngeo, decal);

    PbrSurface s;
    s.albedo = decal.albedo;
    s.ao = decal.orm.x;
    s.roughness = decal.orm.y;
    s.metallic = decal.orm.z;
    s.N = decal.N;
    float3 color = shadeLightsPbr(s, Ngeo, P, ambientOcclusionAt(fragCoord)); // × the screen-space AO (ADR 0165)
    return float4(applyFog(color + decal.emission, P), 1.0);
}
