using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// #261 (ADR 0300): the probe relight's work per frame at the default budget, one Forest-sized z slice (129 × 8 = 1032
/// probes) of a relightable bake re-integrated on the calling thread: the sun from the path table, the sky, the nearest
/// probe's bounce of the previous sweep, per stored hit. A sunlit floor with a row of walls; 32 relight rays per probe.
/// </summary>
[MemoryDiagnoser]
public class ProbeRelightBenchmarks
{
    private ProbeRelighter _relighter = null!;

    [GlobalSetup]
    public void Setup()
    {
        var path = new ProbeSunPath(40f, 172, 0f);
        var builder = new ProbeBakeSceneBuilder();
        AddQuad(builder, new(-80, 0, -80), new(-80, 0, 80), new(80, 0, 80), new(80, 0, -80), new Vector3(0.5f));
        for (var i = -4; i <= 4; i++)
            AddQuad(builder, new(i * 14f, 0, -0.5f), new(i * 14f + 6f, 0, -0.5f), new(i * 14f + 6f, 6f, -0.5f), new(i * 14f, 6f, -0.5f), new Vector3(0.7f, 0.3f, 0.2f));
        var grid = new ProbeGrid(ProbeLayout.Box, new Vector3(-64f, 0.5f, -2f), new Vector3(1f, 1f, 2f), 129, 8, 3, []);
        var settings = new ProbeBakeSettings { RaysPerProbe = 64, Bounces = 2, SunPath = path, RelightRays = 32 };
        var data = ProbeBaker.Bake(builder.Build(excludeLighting: true), grid, settings).Data;
        _relighter = new ProbeRelighter(data.Relight!, data);
        Span<Vector3> sky = stackalloc Vector3[9];
        ShL2Rgb.UniformInto(new Vector3(0.3f, 0.4f, 0.6f), sky);
        _relighter.SetLighting(17f, path.SunDirection(17f), new Vector3(3f, 2.6f, 2.2f), sky);
    }

    private static void AddQuad(ProbeBakeSceneBuilder builder, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 albedo) =>
        builder.AddTriangles([a, b, c, d], [0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2], albedo); // both sides

    [Benchmark]
    public void RelightSlice() => _relighter.RelightSlices(1, 2);
}
