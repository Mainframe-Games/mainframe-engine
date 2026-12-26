import mainframe.spatial;
import noise;
// The sand and the rocks of the beach. The red of the vertex colour is how much of the ground is rock. The simulated water over a place
// (water_publish) makes it wet and throws light on it.

struct Material
{
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D surface;
    float patchSize = 64.0;
    [color] float3 drySand = float3(0.74, 0.62, 0.46);
    [color] float3 wetSand = float3(0.42, 0.32, 0.23);
    [color] float3 rock = float3(0.44, 0.41, 0.38);
};

float relief(float2 p, float rock)
{
    float sand = 0.012 * fbm(p * 2.3, 3) + 0.0025 * sin(p.x * 11.0 + 9.0 * valueNoise(p * 0.5)) * valueNoise(p * 0.3 + 5.0);
    return lerp(sand, 0.28 * fbm(p * 1.4 + 9.0, 4), rock);
}

void fragment(inout SurfaceFragment s, Material m)
{
    float3 world = mul(float4(s.vertex, 1.0), s.invViewMatrix).xyz;
    float2 uv = world.xz / m.patchSize + 0.5;
    bool inside = all(uv > 0.0) && all(uv < 1.0);
    float rock = smoothstep(0.35, 0.65, s.color.r + 0.25 * (valueNoise(world.xz * 2.1) - 0.5));
    // On a steep side the noise runs along the wall instead of being drawn out over it.
    float3 up = mul(s.normal, (float3x3)s.invViewMatrix);
    float2 place = world.xz + float2(0.0, 1.0) * world.y * (1.0 - saturate(up.y)) * 1.7;

    // What the waves have reached lately is not known yet, so the ground near the still sea counts as wet.
    float2 water = inside ? m.surface.Sample(uv).xy : float2(0.0, max(-world.y, 0.0));
    float covered = water.y > 0.002 ? max(water.x - world.y, 0.0) : 0.0;
    float reach = 0.22 + 0.16 * (fbm(world.xz * 0.35, 2) - 0.5);
    float wet = max(smoothstep(0.0, 0.01, covered), 1.0 - smoothstep(reach - 0.12, reach + 0.12, world.y));

    float distance = length(s.vertex);
    float fine = saturate(1.0 - distance / 45.0);
    const float STEP = 0.03;
    float height = relief(place, rock);
    float2 bump = float2(relief(place + float2(STEP, 0.0), rock) - height, relief(place + float2(0.0, STEP), rock) - height) / STEP;
    float3 normal = normalize(up - float3(bump.x, 0.0, bump.y) * fine * (1.0 - 0.6 * wet * (1.0 - rock)));
    s.normal = normalize(mul(normal, (float3x3)s.viewMatrix));

    float patches = fbm(world.xz * 0.22 + 3.0, 3);
    float grain = lerp(0.5, valueNoise(place * 60.0), saturate(1.0 - distance / 14.0));
    float3 sand = lerp(m.drySand, m.wetSand, wet) * (0.86 + 0.18 * patches + 0.2 * (grain - 0.5));
    float layers = fbm(float2(world.y * 3.0, place.x * 0.35) + place.yx * 0.2, 4);
    float3 stone = m.rock * (0.55 + 0.8 * layers) * lerp(1.0, 0.5, wet);
    s.albedo = lerp(sand, stone, rock);
    s.roughness = lerp(lerp(0.95, 0.42, wet), lerp(0.85, 0.4, wet), rock);

    float light = caustics(world.xz * 1.6, s.time) * smoothstep(0.03, 0.35, covered) * exp(-0.9 * covered);
    s.albedo *= 1.0 + 1.3 * light * fine;
}
