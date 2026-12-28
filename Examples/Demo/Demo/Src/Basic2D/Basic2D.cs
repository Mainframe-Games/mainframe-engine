using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Turns, or shows rays that do, until the "Pause animation" switch holds it.</summary>
[Component]
public struct Animated2D;

/// <summary>A camera with the zoom of the page's slider.</summary>
[Component]
public struct Zoomed;

/// <summary>Rays that slowly rotate and pulse around the middle, drawn with <see cref="CanvasDrawing.DrawLine"/>.</summary>
public sealed class SunRays : CanvasDrawing
{
    [Export(Range = "4,64,1")] public int Rays { get; set; } = 18;
    [Export(Range = "0,500,1")] public float Inner { get; set; } = 90f;
    [Export(Range = "0,800,1")] public float Outer { get; set; } = 180f;
    [Export] public Vector4 Color { get; set; } = new(1f, 0.85f, 0.4f, 0.55f);

    /// <summary>Seconds they have turned for.</summary>
    public float Time { get; private set; }

    public void Advance(float delta)
    {
        Time += delta;
        QueueRedraw();
    }

    protected override void OnDraw()
    {
        for (var i = 0; i < Rays; i++)
        {
            var angle = i * MathF.Tau / Rays + Time * 0.15f;
            var length = Outer + MathF.Sin(Time * 2f + i) * 18f;
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            DrawLine(dir * Inner, dir * length, Color, width: 6f, antialiased: true);
        }
    }
}

/// <summary>The Basic 2D scene: the moons and the rays, and the controls for the camera's zoom and pausing them.</summary>
public static partial class Basic2D
{
    private const float DegreesPerSecond = 30f;
    private static readonly StringName s_zoom = "zoom", s_paused = "paused";

    [System]
    [With(typeof(Animated2D))]
    [Without(typeof(Drawing))]
    private static void Turn(ref LocalTransform2D place, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        if (!pages.Value[scene.Value["panel"]].Get(s_paused, false))
            place.Rotation += float.DegreesToRadians(DegreesPerSecond) * (float)time.Value.Delta;
    }

    [System]
    [With(typeof(Animated2D))]
    private static void Shine(in Drawing drawing, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        if (!pages.Value[scene.Value["panel"]].Get(s_paused, false))
            (drawing.Picture.Value as SunRays)?.Advance((float)time.Value.Delta);
    }

    [System]
    [With(typeof(Zoomed))]
    private static void Zoom(ref CameraView2D camera, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        camera.Zoom = new Vector2(pages.Value[scene.Value["panel"]].Get(s_zoom, 1f));
}
