using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>The hero that the controls drive.</summary>
[Component]
public struct ShownHero
{
    /// <summary>How often its animation looped.</summary>
    public int Loops { readonly get; internal set; }
}

/// <summary>Plays its animation this fast, times the "Speed" slider; a negative one plays backwards.</summary>
[Component]
public struct Spinning(float speed)
{
    public float Speed = speed;
}

/// <summary>Walks back and forth between two places, its picture turned the way it goes.</summary>
[Component]
public struct Patrol2D
{
    public float MinX, MaxX;

    /// <summary>In pixels per second.</summary>
    public float Speed;

    internal bool Back;
}

/// <summary>The Sprites 2D scene: the patrol, and the controls: the showcase's animation, its direction and flip, one speed for every sprite, and pausing everything.</summary>
public static partial class Sprites2D
{
    private static readonly StringName s_animation = "animation", s_speed = "speed", s_backwards = "backwards", s_flip = "flip", s_paused = "paused";
    private static readonly StringName s_frame = "frame", s_frames = "frames", s_loops = "loops";

    [System]
    private static void Show(
        Entity entity, ref SpriteAnimator animator, ref Sprite sprite, ref ShownHero showcase, EventReader<SpriteAnimationLooped> looped, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        var values = pages.Value[scene.Value["panel"]];
        StringName animation = values.Get(s_animation, "idle");
        if (animation != animator.Animation)
            showcase.Loops = 0;
        foreach (ref readonly var it in looped)
            showcase.Loops += it.Entity == entity ? 1 : 0;
        animator.Animation = animation;
        animator.Speed = values.Get(s_speed, 1f) * (values.Get(s_backwards, false) ? -1f : 1f);
        animator.Paused = values.Get(s_paused, false);
        sprite.FlipH = values.Get(s_flip, false);
        values.Set(s_frame, animator.Frame + 1);
        values.Set(s_frames, animator.Frames.Value?.GetFrameCount(animation.Value) ?? 0);
        values.Set(s_loops, showcase.Loops);
    }

    [System]
    private static void Spin(ref SpriteAnimator animator, in Spinning spinning, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        var values = pages.Value[scene.Value["panel"]];
        animator.Speed = spinning.Speed * values.Get(s_speed, 1f);
        animator.Paused = values.Get(s_paused, false);
    }

    [System]
    private static void Walk(ref LocalTransform2D place, ref Sprite sprite, ref Patrol2D patrol, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        if (pages.Value[scene.Value["panel"]].Get(s_paused, false))
            return;
        ref var x = ref place.Translation.X;
        x += (patrol.Back ? -patrol.Speed : patrol.Speed) * (float)time.Value.Delta;
        if (x > patrol.MaxX || x < patrol.MinX)
        {
            patrol.Back = !patrol.Back;
            x = Math.Clamp(x, patrol.MinX, patrol.MaxX);
        }

        sprite.FlipH = patrol.Back;
    }
}
