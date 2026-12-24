using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Basic2DSceneTests() : SceneTest("basic_2d")
{
    [Fact]
    public void TheSkyIsADuskGradientOverAFlatBackdrop()
    {
        var gradient = Shape("gradient");
        Assert.NotEqual(Vector4.Zero, gradient.ColorBottom);
        Assert.Equal(Shape("sky").Color, gradient.Color);
        // The haze continues the gradient's bottom colour down to the sky's lower edge.
        var (haze, at) = (Shape("haze"), Read<LocalTransform2D>("haze").Translation);
        Assert.Equal(gradient.ColorBottom, haze.Color);
        Assert.Equal((450f, Basic2DScene.SkySize.Y / 2), (at.Y - haze.Size.Y / 2, at.Y + haze.Size.Y / 2));
    }

    [Fact]
    public void TheSkyCoversTheVisibleAreaAtMinimumZoomOnAFullHdCanvas()
    {
        var sky = Shape("sky");
        Assert.True(sky.Size.X / 2 >= 960f / 0.5f && sky.Size.Y / 2 >= 540f / 0.5f, sky.Size.ToString());
        Assert.True(Shape("gradient").Size.X / 2 >= 960f / 0.5f);
        Assert.True(Basic2DScene.HillHalfWidth >= 960f / 0.5f && Basic2DScene.HillBottom >= 540f / 0.5f);
    }

    [Fact]
    public void HillsSpanTheScreenAndCloseAtTheBottom()
    {
        foreach (var name in new[] { "farHills", "midHills", "nearHills" })
        {
            var points = Shape(name).Points;
            Assert.Equal((-2000f, 2000f), (points.Min(static p => p.X), points.Max(static p => p.X)));
            Assert.Equal((new Vector2(2000, 1200), new Vector2(-2000, 1200)), (points[^2], points[^1]));
        }
    }

    [Fact]
    public void PausingStopsTheMoonsAndTheRays()
    {
        var rays = (SunRays)Read<Drawing>("rays").Picture.Value!;
        Vector2 Moon() => Read<GlobalTransform2D>("moon0").Value.Origin;
        var (moon, time) = (Moon(), rays.Time);
        Tick();
        Assert.True(Moon() != moon && rays.Time > time);
        Assert.Equal(110f, Vector2.Distance(Moon(), Read<LocalTransform2D>("logo").Translation), 2);

        Panel.Set("paused", true);
        (moon, time) = (Moon(), rays.Time);
        Tick(10);
        Assert.Equal((moon, time), (Moon(), rays.Time));
        Panel.Set("paused", false);
        Tick();
        Assert.True(Moon() != moon && rays.Time > time);
    }

    [Fact]
    public void TheSliderZoomsTheCameraOnBothAxes()
    {
        Panel.Set("zoom", 1.5f);
        Tick();
        Assert.Equal(new Vector2(1.5f), Read<CameraView2D>("camera").Zoom);
    }
}
