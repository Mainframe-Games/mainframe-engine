import mainframe.spatial;
// Render-test spatial shader (docs/shaders/compute.md#textures): a plane displaced and coloured by a texture that compute
// passes write: height in x, slope in y and z, crests in w.

struct Material
{
    Sampler2D surface;
};

struct Varyings
{
    float crest;
};

void vertex(inout SurfaceVertex v, Material m, out Varyings o)
{
    float4 texel = m.surface.SampleLevel(v.uv, 0.0);
    v.vertex.y += texel.x;
    v.normal = normalize(float3(-texel.y, 1.0, -texel.z));
    o.crest = texel.w;
}

void fragment(inout SurfaceFragment s, Material m, Varyings i)
{
    s.albedo = lerp(float3(0.10, 0.25, 0.45), float3(0.9, 0.5, 0.2), i.crest);
    s.roughness = 0.5;
}
