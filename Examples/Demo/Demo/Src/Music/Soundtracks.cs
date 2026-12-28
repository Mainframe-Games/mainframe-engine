using MainframeEngine;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Music that the controls of the page change and a <see cref="MusicPicture"/> shows.</summary>
[Component]
public struct Soundtrack
{
    internal bool Ending; // a stop is on its way
}

/// <summary>
/// The Music scene's controls: the <c>intensity</c> slider, the <c>area</c> select (Calm / Combat), the Hit stinger and a music toggle, plus what plays (section, bar.beat,
/// the scheduled transition and its countdown).
/// </summary>
public static partial class Soundtracks
{
    private static readonly StringName s_intensity = "intensity", s_area = "area", s_music = "music", s_hit = "hit";
    private static readonly StringName s_section = "section", s_bar = "bar", s_beat = "beat", s_pending = "pending", s_seconds = "seconds";

    [System]
    private static void Control(
        Entity entity, ref MusicPlayer player, ref Soundtrack track, EventReader<UiAction> actions, ResMut<MusicPlayers> music, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        var values = pages.Value[scene.Value["panel"]];
        var wanted = values.Get(s_music, true);
        if (music.Value.Of(entity) is not { Director: { } director } now)
            return;

        now.SetParameter("intensity", values.Get(s_intensity, now.GetParameter("intensity")));
        now.SetParameter("area", values.Get(s_area, 0) == 1 ? "Combat" : "Calm");
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_hit)
                now.TriggerStinger("hit");
        }

        if (wanted)
            player.Playing = true;
        else if (!track.Ending)
            now.Stop(MusicQuantize.Bar, fadeBeats: 2f);
        track.Ending = !wanted;

        var position = now.GetPosition();
        values.Set(s_section, NameOf(director, position.Section));
        values.Set(s_bar, position.Bar);
        values.Set(s_beat, position.Beat);
        values.Set(s_pending, NameOf(director, now.PendingTransition));
        values.Set(s_seconds, MathF.Truncate(MathF.Max(now.PendingSeconds, 0f) * 10f) / 10f);
    }

    private static string NameOf(MusicDirector director, string? section) =>
        section is not null && director.Plan.FindSection(section) is var found and >= 0 ? director.Plan.Sections[found].Name : "";

    [System]
    [With(typeof(Soundtrack))]
    private static void Draw(Entity entity, in Drawing drawing, EventReader<MusicEvent> events, ResMut<MusicPlayers> music, Res<ScheduleTime> time)
    {
        if (drawing.Picture.Value is not MusicPicture picture || music.Value.Of(entity) is not { } now)
            return;
        foreach (ref readonly var it in events)
        {
            if (it.Kind == MusicEventKind.Beat)
                picture.Beat(it.Beat);
        }

        picture.Show(now, (float)time.Value.Delta);
    }
}
