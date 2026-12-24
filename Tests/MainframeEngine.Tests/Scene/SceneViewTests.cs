using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>From a point of the window into the world and back: <see cref="SceneView"/>, and <see cref="CameraView.RayThrough"/> for code that has the camera.</summary>
public sealed class SceneViewTests : IDisposable
{
    private static readonly CameraView Camera = new() { Fov = 60f };
    private static readonly LocalTransform Eye = new(new Vector3(0, 0, 10)); // looks down -Z

    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    private SceneView See(Vector2 size, LocalTransform? eye = null)
    {
        _tree.Root.SetSize(size);
        _tree.World.Spawn(eye ?? Eye, Camera);
        _tree.Tick(new GameTime());
        _tree.Tick(new GameTime()); // the view is that of the last frame
        return _tree.World.Resource<SceneView>();
    }

    [Fact]
    public void TheMiddleLooksForwardAndTheTopLeftUpAndLeft()
    {
        var view = See(new Vector2(400, 200));
        Assert.True(view.HasCamera);
        var (origin, direction) = view.RayThrough(new Vector2(200, 100));
        Assert.Equal(new Vector3(0, 0, 10), origin);
        Assert.True(Vector3.Distance(-Vector3.UnitZ, direction) < 1e-4f, direction.ToString());

        (_, direction) = view.RayThrough(Vector2.Zero);
        Assert.Equal(1f, direction.Length(), 4);
        // Up half the vertical field, tan 30°, and left twice that in a view twice as wide as high.
        Assert.Equal(MathF.Tan(MathF.PI / 6f), direction.Y / -direction.Z, 3);
        Assert.Equal(-2f * MathF.Tan(MathF.PI / 6f), direction.X / -direction.Z, 3);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(400, 0)]
    [InlineData(0, 200)]
    public void AViewWithoutAreaLooksForwardNotNaN(float width, float height)
    {
        var (origin, direction) = Camera.RayThrough(GlobalTransform.From(Eye), new Vector2(10, 10), new Vector2(width, height));
        Assert.Equal((Eye.Translation, -Vector3.UnitZ), (origin, direction));
    }

    [Theory]
    [InlineData(0f, 0f, 0f)]
    [InlineData(2f, 1.5f, -3f)]
    [InlineData(-4f, -2f, 5f)]
    public void TheRayThroughWhereAPointIsSeenGoesThroughThePoint(float x, float y, float z)
    {
        var eye = new LocalTransform(new Vector3(1f, 2f, 10f), Quaternion.CreateFromYawPitchRoll(0.1f, -0.2f, 0.05f));
        var size = new Vector2(400, 200);
        var view = See(size, eye);
        var point = new Vector3(x, y, z);
        Assert.True(view.TryPointAt(point, out var seen));

        Through(view.RayThrough(seen));
        Through(Camera.RayThrough(GlobalTransform.From(eye), seen, size));

        void Through((Vector3 Origin, Vector3 Direction) ray)
        {
            var along = Vector3.Dot(point - ray.Origin, ray.Direction);
            Assert.True(along > 0f);
            Assert.True(Vector3.Distance(ray.Origin + ray.Direction * along, point) < 1e-3f);
        }
    }

    [Fact]
    public void WhatIsBehindTheCameraIsNowhere()
    {
        Assert.False(default(SceneView).TryPointAt(Vector3.Zero, out _));
        var view = See(new Vector2(400, 200));
        Assert.True(view.TryPointAt(new Vector3(-1, 1, 0), out var point));
        Assert.True(point.X < 200 && point.Y < 100, point.ToString());
        Assert.False(view.TryPointAt(new Vector3(0, 0, 11), out _));
        Assert.False(view.TryPointAt(new Vector3(0, 0, 10), out _));
        Assert.True(view.TryPointAt(new Vector3(100, 0, 0), out point)); // past the edge
        Assert.True(point.X > 400);
    }
}
