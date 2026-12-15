import mainframe.spatial;
// Render-test spatial shader (issue #262): an opaque surface that draws both sides, nothing else.

[cull(Cull.Disabled)]
struct Material
{
    [color] float3 albedo = float3(0.9, 0.25, 0.2);
};

void fragment(inout SurfaceFragment s, Material m)
{
    s.albedo = m.albedo;
    s.roughness = 0.8;
}
