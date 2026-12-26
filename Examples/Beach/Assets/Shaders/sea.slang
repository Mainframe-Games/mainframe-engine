import mainframe.spatial;
// The water of the patch as a grey sheet (B0 of docs/proposals/beach-simulation-demo.md), displaced by what water_publish
// wrote: height, depth, slope along x and z.

struct Material
{
    [filter(Filter.Linear), repeat(Repeat.Disabled)] Sampler2D surface;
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
    s.albedo = lerp(float3(0.62, 0.66, 0.68), float3(0.30, 0.34, 0.37), saturate(depth / 2.0));
    s.roughness = 0.35;
}
