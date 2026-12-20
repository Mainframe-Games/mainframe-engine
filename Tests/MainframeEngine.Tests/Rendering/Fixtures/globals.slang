import mainframe.spatial;
// Fixture (SurfaceShaderTests): global shader parameters (ADR 0308) next to a material with a texture, so the globals block
// sits after it (binding 2); Globals comes first among the functions' optional parameters.

struct Material
{
    [color] float3 base = float3(1.0, 1.0, 1.0);
    Sampler2D pattern;
};

struct Globals
{
    float lift;
    [color] float3 tint = float3(1.0, 1.0, 1.0);
};

void vertex(inout SurfaceVertex v, Globals g, Material m)
{
    v.vertex.y += g.lift;
}

void fragment(inout SurfaceFragment s, Globals g, Material m)
{
    s.albedo = m.base * m.pattern.Sample(s.uv).rgb * g.tint;
    s.roughness = 0.8;
}
