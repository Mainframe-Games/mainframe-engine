using System.Numerics;
using MainframeEngine;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Goes left and right across the screen.</summary>
[Component]
public struct Sweeping()
{
    /// <summary>To either side.</summary>
    public float HalfWidth = 520f;

    /// <summary>Rounds per second.</summary>
    public float Speed = 0.35f;

    internal float Time;
}

/// <summary>What a click on the canvas leaves.</summary>
[Component]
public struct ClickRings
{
    public ResourceHandle<AudioStream> Sound;

    /// <summary>At its largest.</summary>
    public ResourceHandle<CanvasDrawing> Ring;
}

/// <summary>Grows and fades for a second, and is gone.</summary>
[Component]
public struct FadingRing
{
    internal float Age;
}

/// <summary>The Audio 2D scene: the sweep, the blips where the mouse is clicked, and the controls for the buses and for the emitter's panning and range.</summary>
public static partial class Audio2D
{
    private static readonly StringName s_master = "master", s_sfx = "sfx", s_music = "music", s_panning = "panning", s_distance = "distance", s_click = "click";

    [System]
    private static void Sweep(ref LocalTransform2D place, ref Sweeping sweep, ref AudioEmitter2D emitter, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        sweep.Time += (float)time.Value.Delta;
        place.Translation.X = MathF.Sin(sweep.Time * MathF.Tau * sweep.Speed) * sweep.HalfWidth;
        var values = pages.Value[scene.Value["panel"]];
        emitter.PanningStrength = values.Get(s_panning, 1f);
        emitter.MaxDistance = values.Get(s_distance, Audio2DScene.Range);
    }

    /// <summary>Clicks leave rings, and the faders move the buses, while the scene with the <see cref="ClickRings"/> is shown.</summary>
    [System]
    [With(typeof(ClickRings))]
    private static void Mix(ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (servers.Value.Get<AudioServer>() is not { } audio)
            return;
        var values = pages.Value[scene.Value["panel"]];
        var borrowed = settings.Value.For(scene.Value);
        Follow(audio.Master, s_master);
        Follow(audio.GetBus("SFX"), s_sfx);
        Follow(audio.GetBus("Music"), s_music);

        void Follow(AudioBus? bus, StringName fader)
        {
            if (bus is not null)
                borrowed.Set(bus, static b => b.VolumeDb, static (b, db) => b.VolumeDb = db, values.Get(fader, bus.VolumeDb));
        }
    }

    [System]
    private static void Click(in ClickRings rings, EventReader<ActionInput> input, Res<CanvasView> view, Commands commands)
    {
        foreach (ref readonly var it in input)
        {
            if (it.Action == s_click && it.Pressed)
            {
                var ring = commands.Spawn(new LocalTransform2D(view.Value.ToCanvas(it.Position)), new Drawing(rings.Ring), new DrawOrder(5), new FadingRing());
                commands.Add(ring, new AudioEmitter2D(rings.Sound) { Bus = "SFX", VolumeDb = -4f });
            }
        }
    }

    [System]
    private static void Fade(Entity entity, ref LocalTransform2D place, ref Drawing drawing, ref FadingRing ring, Res<ScheduleTime> time, Commands commands)
    {
        ring.Age += (float)time.Value.Delta;
        if (ring.Age >= 1f)
            commands.Despawn(entity);
        place.Scale = new Vector2(float.Lerp(0.3f, 1f, ring.Age));
        drawing.Color.A = MathF.Max(1f - ring.Age, 0f);
    }
}
