import mainframe.spatial;
// The water of the patch without a beach as a grey sheet (docs/proposals/beach-simulation-demo.md), white where it foams, displaced by what water_publish
// wrote: height, depth, slope along x and z; foam.

struct Material
{
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D surface;
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D drift;
};

void vertex(inout SurfaceVertex v, Material m)
{
    float4 texel = m.surface.SampleLevel(v.uv, 0.0);
    v.vertex.y = texel.x;
    v.normal = normalize(float3(-texel.z, 1.0, -texel.w));
}

void fragment(inout SurfaceFragment s, Material m)
{
    float depth = m.surface.Sample(s.uv).y;
    s.albedo = lerp(float3(0.34, 0.38, 0.40), float3(0.14, 0.18, 0.21), saturate(depth / 2.0));
    s.albedo = lerp(s.albedo, float3(0.95), m.drift.Sample(s.uv).x);
    s.roughness = 0.35;
}
