using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Moves along its curve this fast, times the "Speed" slider of the scene, unless its "Pause" switch is on.</summary>
/// <param name="speed">Units per second.</param>
[Component]
public struct Paced(float speed)
{
    public float Speed = speed;
}

/// <summary>The controls that the two Paths scenes have in common.</summary>
public static partial class Pace
{
    private static readonly StringName s_speed = "speed", s_paused = "paused";

    /// <summary>What the controls multiply speeds with.</summary>
    public static float Of(UiPages pages, SceneEntities scene)
    {
        var values = pages[scene["panel"]];
        var speed = values.Get(s_speed, 1f);
        return values.Get(s_paused, false) ? 0f : speed;
    }

    [System]
    private static void Set2D(ref PathFollower2D follower, in Paced paced, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        follower.Speed = paced.Speed * Of(pages.Value, scene.Value);

    [System]
    private static void Set3D(ref PathFollower3D follower, in Paced paced, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        follower.Speed = paced.Speed * Of(pages.Value, scene.Value);

    /// <summary>How far something came between two offsets on a closed curve, forwards or backwards.</summary>
    public static float Between(float from, float to, float length)
    {
        var step = to - from;
        return step < -length / 2 ? step + length : step > length / 2 ? step - length : step;
    }
}
