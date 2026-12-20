import mainframe.spatial;
// Render test (issue #312, ADR 0308): global shader parameters without a material. RenderServer.SetGlobalShaderParameter
// sets them by name; the globals block sits at binding 1 of the material set, read in every pass (the lift moves the
// quad in the colour, depth, shadow and ID passes alike).

struct Globals
{
    [color] float3 tint = float3(1.0, 1.0, 1.0);
    float lift;
};

void vertex(inout SurfaceVertex v, Globals g)
{
    v.vertex.y += g.lift;
}

void fragment(inout SurfaceFragment s, Globals g)
{
    s.albedo = g.tint;
    s.roughness = 0.8;
}
