using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>ADR 0306: binning a view's unshadowed lights into its froxel clusters, as <c>FrameContext</c> does every frame.</summary>
[MemoryDiagnoser]
public class LightClusterBenchmarks
{
    private readonly LightEnvironment _lights = new();
    private readonly LightClusters _clusters = new();
    private readonly byte[] _buffer = new byte[LightClusters.BufferSize];
    private PerspectiveCamera _camera = null!;

    [GlobalSetup]
    public void Setup()
    {
        _camera = new PerspectiveCamera
        {
            Position = new Vector3(0, 12, 60),
            Forward = Vector3.Normalize(new Vector3(0, -0.3f, -1f)),
            AspectRatio = 16f / 9f,
            FieldOfView = 60f,
            Near = 0.1f,
            Far = 500f,
        };
        for (var i = 0; i < 2000; i++)
        {
            var position = new Vector3(i % 50 * 4 - 100, 1f, i / 50 * 4 - 100);
            if ((i & 3) == 0)
                _lights.SpotLights.Add(new SpotLight { Position = position, Direction = -Vector3.UnitY, Range = 6f, OuterConeAngle = 40f, CastsShadows = false });
            else
                _lights.PointLights.Add(new PointLight { Position = position, Range = 6f, CastsShadows = false });
        }

        Bin2000();
    }

    [Benchmark(Description = "Bin 2,000 lights into a view's clusters")]
    public int Bin2000() => _clusters.Build(_lights, _camera.ViewMatrix, _camera.ProjectionMatrix, _buffer);
}
