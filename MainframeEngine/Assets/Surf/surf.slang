import mainframe.spatial;
import mainframe.noise;
import mainframe.sea_waves;
// The sea. Inside the patch its shape, depth, flow and foam are the simulated ones (water_publish), outside it is the sum of waves
// that the edge of the patch is steered to. The colour is already multiplied by the alpha, so that the sky's reflection does not
// fade where the water is clear.

// Writes depth: a wave behind another one must not be drawn over it.
[blend(Blend.PremulAlpha), alpha(Alpha.Blend), cull(Cull.Disabled), depthDraw(DepthDraw.Always)]
struct Material
{
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D surface;
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D drift;
    float patchSize = 64.0;
    [color] float3 deep = float3(0.02, 0.24, 0.31);
    [color] float3 shallow = float3(0.16, 0.52, 0.52);
};

struct Globals
{
    float4 surf_wave0;
    float4 surf_wave1;
    float4 surf_wave2;
    float4 surf_wave3;
    float surf_depth = 3.0;
};

struct Varyings
{
    float height; // above the still sea
};

// Metres inside the patch over which the drawn water goes from the waves to the simulation.
static const float SEAM = 3.0;

float openSea(Globals g, float2 place)
{
    float height = seaWave(g.surf_wave0, g.surf_depth, place).x + seaWave(g.surf_wave1, g.surf_depth, place).x
        + seaWave(g.surf_wave2, g.surf_depth, place).x + seaWave(g.surf_wave3, g.surf_depth, place).x;
    return height;
}

float2 openSeaSlope(Globals g, float2 place)
{
    return seaWaveSlope(g.surf_wave0, place) + seaWaveSlope(g.surf_wave1, place) + seaWaveSlope(g.surf_wave2, place) + seaWaveSlope(g.surf_wave3, place);
}

/// 0 in the open sea, 1 where only the simulation counts.
float simulated(float2 place, float patchSize)
{
    return smoothstep(0.0, SEAM, place.x + 0.5 * patchSize);
}

/// The far sea is too coarse a mesh for its waves, so they flatten out.
float calm(float2 place)
{
    return 1.0 - smoothstep(45.0, 170.0, length(place));
}

void vertex(inout SurfaceVertex v, Material m, Globals g, out Varyings o)
{
    float2 place = v.vertex.xz;
    float share = simulated(place, m.patchSize);
    float height = share > 0.0 ? m.surface.SampleLevel(v.uv, 0.0).x : 0.0;
    v.vertex.y = lerp(openSea(g, place) * calm(place), height, share);
    o.height = v.vertex.y;
}

/// The slope of small waves that the simulation does not have.
float2 rippleSlope(float2 p, float time)
{
    return 0.055 * fbmSlope(p * 1.1 + float2(time * 0.5, time * 0.12), 3).yz + 0.0774 * fbmSlope(p * 4.3 - float2(time * 0.35, -time * 0.6), 2).yz;
}

/// Foam in bubbles and streaks: `amount` says how much of the noise shows.
float froth(float2 p, float amount)
{
    float bubbles = 0.65 * fbm(p * 1.9, 3) + 0.35 * valueNoise(p * 11.0);
    return smoothstep(1.0 - amount, 1.25 - 0.75 * amount, bubbles + 0.15);
}

void fragment(inout SurfaceFragment s, Material m, Globals g, Varyings i)
{
    // Metres from the middle of the patch, along its own axes.
    float2 place = (s.uv - 0.5) * m.patchSize;
    float share = simulated(place, m.patchSize);
    float4 surface = float4(0.0, 60.0, 0.0, 0.0);
    float3 drift = 0.0;
    if (share > 0.0)
    {
        surface = m.surface.Sample(s.uv);
        drift = m.drift.Sample(s.uv).xyz;
        // The front of the last thin water is ragged, as the sand under it is.
        float ragged = 0.002 + 0.012 * fbm(place * 3.1, 3);
        if (share >= 1.0 && surface.y < ragged)
            discard;
        surface.y = max(surface.y, 0.0);
    }

    // The sea floor falls away from the edge of the patch.
    float outside = g.surf_depth + 0.35 * max(-0.5 * m.patchSize - place.x, 0.0) + i.height;
    float depth = lerp(outside, surface.y, share);
    float2 slope = lerp(openSeaSlope(g, place) * calm(place), surface.zw, share);

    // Ripples and foam go with the flow. They are carried for one second and start over, twice, half a second apart, so that they never
    // stretch and never jump.
    float distance = length(s.vertex);
    float2 flow = drift.yz * share;
    float first = frac(s.time);
    float second = frac(s.time + 0.5);
    float even = abs(2.0 * first - 1.0);
    float2 a = place - flow * (first - 0.5);
    float2 b = place - flow * (second - 0.5) + 31.7;
    float near = saturate(1.0 - distance / 160.0);
    float2 ripples = 0.0;
    if (near > 0.0)
        ripples = lerp(rippleSlope(a, s.time), rippleSlope(b, s.time), even) * near * smoothstep(0.0, 0.4, depth);
    float3 normal = normalize(float3(-slope.x - ripples.x, 1.0, -slope.y - ripples.y));
    s.normal = normalize(mul(normal, s.modelViewNormalMatrix));

    float facing = saturate(dot(s.normal, s.view));
    float reflected = 0.02 + 0.98 * pow(1.0 - facing, 5.0);
    // The front of a breaking wave stands on shallow water, but one looks into the wave.
    float path = (depth + 1.6 * share * saturate(length(slope) - 0.1)) / max(facing, 0.35);
    float hidden = 1.0 - exp(-0.55 * path);
    float3 water = lerp(m.shallow, m.deep, 1.0 - exp(-0.5 * depth));

    // A thin line of foam is left where the water ends.
    float rim = (1.0 - smoothstep(0.01, 0.07, depth)) * 0.35 * share;
    float foam = saturate(max(drift.x * share, rim));
    float white = 0.0;
    if (foam > 0.02)
        white = lerp(froth(a, foam), froth(b, foam), even) * smoothstep(0.02, 0.12, foam);

    float cover = lerp(hidden, 1.0, 0.92 * white);
    s.albedo = lerp(water * hidden, float3(0.92, 0.95, 0.96), 0.92 * white);
    s.roughness = lerp(lerp(0.32, 0.08, near), 0.8, white);
    s.emission = m.shallow * 0.35 * share * smoothstep(0.1, 0.8, length(slope)) * (1.0 - white); // the light that comes through a wave
    s.alpha = 1.0 - (1.0 - cover) * (1.0 - reflected);
}
