import mainframe.spatial;
import mainframe.noise;
// Drift logs and coconuts. The UV runs around the body and along it (in metres); the red of the vertex colour is 1 on the cut ends of a log.

struct Material
{
    [color] float3 bark = float3(0.36, 0.29, 0.22);
    [color] float3 cut = float3(0.62, 0.50, 0.35);
    float grain = 1.0; // how much finer the furrows are around than along
};

void fragment(inout SurfaceFragment s, Material m)
{
    float2 place = float2(s.uv.x * 6.0 * m.grain, s.uv.y);
    float furrow = fbm(place * float2(3.0, 1.6) + 2.0, 4);
    float bleached = fbm(place * float2(0.7, 0.9) + 31.0, 3);
    float rings = 0.5 + 0.5 * sin(60.0 * s.uv.y + 4.0 * valueNoise(s.uv * 9.0));
    float3 bark = m.bark * (0.45 + 1.0 * furrow) * lerp(0.8, 1.35, bleached);
    s.albedo = lerp(bark, m.cut * (0.75 + 0.25 * rings), s.color.r);
    s.roughness = 0.8;
}
