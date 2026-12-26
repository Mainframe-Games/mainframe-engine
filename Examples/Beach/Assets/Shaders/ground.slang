import mainframe.spatial;
import noise;
// The sand and the rocks of the beach. The red of the vertex colour is how much of the ground is rock. The simulated water over a place
// (water_publish) makes it wet and throws light on it.

struct Material
{
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D surface;
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D drift;
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D shape;
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D relief;
    float patchSize = 64.0;
    float4 tracks = float4(0.0, 0.0, 1.0, 0.0); // where the tracks are: the corner at -x and -z, the size, and 1 if there are any
    [color] float3 drySand = float3(0.74, 0.62, 0.46);
    [color] float3 wetSand = float3(0.42, 0.32, 0.23);
    [color] float3 murky = float3(0.30, 0.44, 0.40);
    [color] float3 rock = float3(0.44, 0.41, 0.38);
};

float relief(float2 p, float rock)
{
    float sand = 0.012 * fbm(p * 2.3, 3) + 0.0025 * sin(p.x * 11.0 + 9.0 * valueNoise(p * 0.5)) * valueNoise(p * 0.3 + 5.0);
    return lerp(sand, 0.28 * fbm(p * 1.4 + 9.0, 4), rock);
}

/// How wet waves have left the sand around a place. The simulation knows it by cell; over a few cells it fades out, as sand draws water.
float reachedAround(float2 place, Material m)
{
    uint across, down;
    m.drift.GetDimensions(across, down);
    float cell = m.patchSize / float(across);
    float sum = 0.16 * m.drift.Sample(place / m.patchSize + 0.5).w;
    for (int i = 0; i < 12; i++)
    {
        float2 way;
        sincos(i * 1.0472 + (i < 6 ? 0.0 : 0.5236), way.x, way.y);
        sum += (i < 6 ? 0.09 : 0.05) * m.drift.Sample((place + (i < 6 ? 1.1 : 2.3) * cell * way) / m.patchSize + 0.5).w;
    }

    return sum;
}

// The waves have carried sand here or away.
void vertex(inout SurfaceVertex v, Material m)
{
    if (all(v.uv > 0.0) && all(v.uv < 1.0))
        v.vertex.y += m.shape.SampleLevel(v.uv, 0.0).x;
}

void fragment(inout SurfaceFragment s, Material m)
{
    float3 world = mul(float4(s.vertex, 1.0), s.invViewMatrix).xyz;
    float2 uv = world.xz / m.patchSize + 0.5;
    bool inside = all(uv > 0.0) && all(uv < 1.0);
    float rock = smoothstep(0.25, 0.75, s.color.r + 0.3 * (valueNoise(world.xz * 2.1) - 0.5) + 0.35 * (valueNoise(world.xz * 7.0) - 0.5));
    // On a steep side the noise runs along the wall instead of being drawn out over it.
    float3 up = mul(s.normal, (float3x3)s.invViewMatrix);
    if (inside)
    {
        float2 moved = m.shape.Sample(uv).yz * (1.0 - rock);
        up = normalize(up - float3(moved.x, 0.0, moved.y) * up.y);
    }

    float2 place = world.xz + float2(0.0, 1.0) * world.y * (1.0 - saturate(up.y)) * 1.7;

    float2 water = inside ? m.surface.Sample(uv).xy : float2(0.0, max(-world.y, 0.0));
    float covered = max(water.x - world.y, 0.0) * step(0.0, water.y);
    // What a wave has reached dries from the simulation; close above the sea the sand draws water up and stays damp. It dries in patches.
    // The edge runs unevenly through the sand, and around it the damp creeps on a little.
    float2 astray = (float2(fbm(world.xz * 1.7, 3), fbm(world.xz * 1.7 + 23.0, 3)) - 0.5) * 0.7
        + (float2(valueNoise(world.xz * 9.0), valueNoise(world.xz * 9.0 + 41.0)) - 0.5) * 0.12;
    float lately = inside ? reachedAround(world.xz + astray, m) : 0.0;
    float dampTo = 0.1 + 0.08 * (fbm(world.xz * 0.35, 2) - 0.5);
    float damp = 0.6 * (1.0 - smoothstep(dampTo - 0.08, dampTo + 0.08, world.y));
    float drying = 0.3 * fbm(world.xz * 0.9 + 11.0, 3);
    float wet = max(max(smoothstep(0.0, 0.01, covered), damp), smoothstep(0.02 + drying, 0.75 + drying, lately + 0.12 * (valueNoise(world.xz * 23.0) - 0.5) * lately));
    // A film of water lies on it for a few seconds and mirrors the sky.
    float film = smoothstep(0.86, 0.98, lately) * (1.0 - rock);

    float distance = length(s.vertex);
    float fine = saturate(1.0 - distance / 45.0);
    const float STEP = 0.03;
    float height = relief(place, rock);
    float2 bump = float2(relief(place + float2(STEP, 0.0), rock) - height, relief(place + float2(0.0, STEP), rock) - height) / STEP;
    float2 within = (world.xz - m.tracks.xy) / m.tracks.z;
    float3 track = m.tracks.w > 0.0 && all(within > 0.0) && all(within < 1.0) ? m.relief.Sample(within).xyz * (1.0 - rock) : 0.0;
    bump += track.yz / max(fine, 0.2);
    float3 normal = normalize(up - float3(bump.x, 0.0, bump.y) * fine * (1.0 - max(0.6 * wet, 0.9 * film) * (1.0 - rock)));
    s.normal = normalize(mul(normal, (float3x3)s.viewMatrix));

    float patches = fbm(world.xz * 0.22 + 3.0, 3);
    float grain = lerp(0.5, valueNoise(place * 60.0), saturate(1.0 - distance / 14.0));
    float3 sand = lerp(m.drySand, m.wetSand, wet) * (0.86 + 0.18 * patches + 0.2 * (grain - 0.5));
    float layers = fbm(float2(world.y * 3.0, place.x * 0.35) + place.yx * 0.2, 4);
    float3 stone = m.rock * (0.75 + 0.7 * layers) * lerp(1.0, 0.62, wet);
    s.albedo = lerp(sand, stone, rock);
    // Less light reaches the bottom of a dent.
    s.albedo *= 1.0 - 0.45 * saturate(-track.x / 0.05);
    s.roughness = lerp(lerp(lerp(0.95, 0.55, wet), 0.3, film), lerp(0.85, 0.4, wet), rock);

    float light = caustics(world.xz * 1.6, s.time) * smoothstep(0.03, 0.35, covered) * exp(-0.9 * covered);
    s.albedo *= 1.0 + 1.3 * light * fine;

    // Water between here and the eye takes the light of the ground and puts its own in its place, so what lies deep has no hard edge.
    float murk = 1.0 - exp(-1.3 * covered / max(dot(up, float3(0.0, 1.0, 0.0)), 0.6));
    s.albedo = lerp(s.albedo, m.murky, murk);
    s.emission = 0.3 * m.murky * murk * rock;
}
