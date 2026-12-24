using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>Per-draw matrix work: every lit shape reads View/Projection.</summary>
[MemoryDiagnoser]
public class CameraBenchmarks
{
    private readonly PerspectiveCamera _camera3D = new() { Position = new Vector3(0, 5, 10), AspectRatio = 16f / 9f };
    private readonly OrthographicCamera _camera2D = new() { Size = new Vector2(1920, 1080) };

    [Benchmark]
    public Matrix4x4 Camera3DViewProjection() => _camera3D.ViewMatrix * _camera3D.ProjectionMatrix;

    [Benchmark]
    public Matrix4x4 Camera2DViewProjection() => _camera2D.ViewMatrix * _camera2D.ProjectionMatrix;

    [Benchmark]
    public Vector3 Camera3DModifyDirection()
    {
        _camera3D.ModifyDirection(0.1f, 0.05f);
        return _camera3D.Forward;
    }
}
