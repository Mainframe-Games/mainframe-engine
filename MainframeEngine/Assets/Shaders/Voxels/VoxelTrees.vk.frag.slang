// The colour of the trees drawn as cubes (docs/worlds/voxel-trees.md): the pixels whose depth the prepass kept (EQUAL), lit as
// their impostors are (Impostor.vk.frag): PBR, the baked occlusion, light through the leaves.
#include "frame.slang"
#include "shadows.slang"
#include "lights.slang"
#include "fog.slang"
#include "voxel_trees.slang"
#define VOXEL_SET 2
#include "voxel_trees_read.slang"

struct FsOut
{
    float4 color : SV_Target0;
    float depth : SV_Depth;
};

// foliageTranslucency (foliage_lighting.slang), without a material and with a thickness of a half.
float3 voxelTranslucency(VoxelTree tree, float3 albedo, float3 N, float3 worldPos, float directAo)
{
    float amount = tree.tint.w;
    if (amount <= 0.0)
        return float3(0.0);
    float3 ambient = probesActive() ? albedo * amount * probeAmbient(gProbeSample, -N) : float3(0.0);
    if (lights.counts.x == 0)
        return ambient;
    DirLight l = lights.dir[0];
    float3 L = normalize(-l.directionIntensity.xyz);
    float3 V = normalize(lights.cameraPosition.xyz - worldPos);
    float back = saturate((dot(-N, L) + 0.5) / 1.5) * 0.5;
    if (back <= 0.0)
        return ambient;
    float shape = 0.5 + 0.5 * pow(saturate(dot(V, -L)), tree.translucency.w);
    float shadow = lights.counts.w == 0 ? dirShadow(0, worldPos, dot(N, L) < 0.0 ? -N : N, L) : 1.0;
    shadow = lerp(1.0, shadow, l.color.w) * directAo * cloudShadow(worldPos, L);
    return albedo * tree.translucency.xyz * amount * l.color.xyz * l.directionIntensity.w * back * shape * shadow + ambient;
}

[shader("fragment")]
FsOut main(float4 fragCoord : SV_Position)
{
    uint2 pixel = pixels[uint(fragCoord.y) * uint(frame.viewport.x) + uint(fragCoord.x)];
    uint id = pixel.x;
    if (id == 0u)
        discard;
    VoxelTree tree = trees[(id >> kVoxelBits) - 1u];
    uint2 cube = cubes[tree.range.x + (id & ((1u << kVoxelBits) - 1u))];
    float3 world = voxelWorld(tree, voxelPlace(cube.x));
    bool leaf = voxelIsLeaf(cube.y);

    PbrSurface s;
    s.albedo = voxelColor(cube.y) * tree.tint.rgb;
    s.metallic = 0.0;
    s.roughness = leaf ? tree.row3.w : tree.row2.w;
    s.ao = voxelOcclusion(cube.y);
    s.N = normalize(mul(voxelNormal(cube.y), float3x3(tree.row0.xyz, tree.row1.xyz, tree.row2.xyz)));
    // Bark is lit a cube outside: its middle lies behind the surface of the mesh, which casts the shadows. Leaves are lit where they are: outside, those in shade would glow.
    float3 lit = leaf ? world : world + s.N * tree.row0.w;
    float ssao = ambientOcclusionAt(fragCoord);
    float3 V = normalize(lights.cameraPosition.xyz - lit);
    float alpha = clamp(s.roughness, 0.045, 1.0);
    float directAo = ssaoDirect(ssao) * (leaf ? s.ao * s.ao : 1.0);
    float3 color = shadeLightsPbr(s, s.N, lit, ssaoCombine(s.ao, ssao), ssaoSpecularRatio(max(dot(s.N, V), 1e-4), ssao, alpha * alpha), directAo);
    if (leaf)
        color += voxelTranslucency(tree, s.albedo, s.N, lit, directAo);
    FsOut o;
    o.color = float4(applyFog(color, world), 1.0);
    o.depth = asfloat(pixel.y);
    return o;
}
