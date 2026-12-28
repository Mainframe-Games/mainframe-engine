using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>A camera that circles the middle of the world.</summary>
[Component]
public struct OrbitView()
{
    /// <summary>In metres from the axis.</summary>
    public float Radius = 11f;

    public float Height = 4.5f;

    public float DegreesPerSecond = 6f;

    /// <summary>What it looks at.</summary>
    public Vector3 Target = new(0, 1, 0);

    public bool Paused;

    internal float Angle;
}

public static partial class OrbitViews
{
    [System]
    private static void Circle(ref LocalTransform place, ref OrbitView view, Res<ScheduleTime> time)
    {
        if (!view.Paused)
            view.Angle += float.DegreesToRadians(view.DegreesPerSecond) * (float)time.Value.Delta;
        place.Translation = new Vector3(MathF.Sin(view.Angle) * view.Radius, view.Height, MathF.Cos(view.Angle) * view.Radius);
        place.Rotation = EntityBuild.Facing(place.Translation, view.Target);
    }
}
