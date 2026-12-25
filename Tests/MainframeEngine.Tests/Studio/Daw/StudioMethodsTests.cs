extern alias DevTools;

using System.Text.Json;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Audio.Music;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>The <c>music.*</c> methods of the debug link (docs/tools/debug-link.md#music, issue #390).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class StudioMethodsTests
{
    private static JsonElement Ask(StudioHost studio, string method, string parameters = "{}")
    {
        var target = new DebugTarget(studio.Tree, new ProjectSettings(), new GameHostOptions(), static _ => { }, null, null, null);
        using var methods = new DebugMethods(target);
        var reply = methods.Call(new DebugRequest(null!, default, method, JsonElement.Parse(parameters)));
        var block = new float[SongEngine.BlockFrames * 2];
        while (reply.IsReady?.Invoke() == false)
        {
            studio.Tick();
            studio.Tool.Window?.Tab?.Player.Engine.Process(block); // there is no audio thread
        }

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
            reply.Write(json);
        return JsonElement.Parse(stream.ToArray());
    }

    private static string Refused(StudioHost studio, string method, string parameters = "{}") =>
        Assert.Throws<DebugException>(() => Ask(studio, method, parameters)).Message;

    private static string Text(JsonElement state, string name) => state.GetProperty(name).GetString()!;

    private static void SaveAdaptive(string path)
    {
        SongTab.CreateFile(path);
        var song = SongFormat.Load(path).Song;
        var bar = song.TicksPerBar;
        song.Tracks[0].Name = "Bass";
        song.Adaptive = new SongAdaptive
        {
            Layers = [new SongLayer { Id = SongLayer.MainId, Name = "Main" }],
            Sections =
            [
                new SongSection { Id = "s1", Name = "Calm", Start = 0, End = 2 * bar, Loop = true },
                new SongSection { Id = "s2", Name = "Fight", Start = 2 * bar, End = 4 * bar, Loop = true },
                new SongSection { Id = "s3", Name = "Hit", Kind = MusicSectionKind.Stinger, Start = 4 * bar, End = 5 * bar },
            ],
            Parameters =
            [
                new MusicParameterInfo { Name = "area", Kind = MusicParameterKind.Labeled, Labels = ["Field", "Cave"], Max = 1 },
                new MusicParameterInfo { Name = "danger" },
            ],
        };
        SongFormat.Save(song, path);
    }

    [Fact]
    public void OpensASongByNameAndSaysWhatIsThere()
    {
        using var studio = new StudioHost(isOpen: false);
        Assert.False(Ask(studio, "music.state").GetProperty("open").GetBoolean());
        SaveAdaptive(studio.SongPath("Theme"));

        var state = Ask(studio, "music.open", """{ "song": "theme", "view": "pane=mixer&track=bass&bar=3" }""");
        Assert.True(state.GetProperty("open").GetBoolean());
        Assert.Equal("Assets/Music/Theme.mfsong", Text(state, "song"));
        Assert.Equal("no", Text(state, "playing"));
        Assert.Equal("1:1", Text(state, "position"));
        Assert.Equal("Calm,Fight", string.Join(',', state.GetProperty("sections").EnumerateArray()));
        Assert.Equal("Hit", string.Join(',', state.GetProperty("stingers").EnumerateArray()));
        Assert.Equal("Field", Text(state.GetProperty("parameters"), "area"));
        Assert.Equal(SongBottomPanel.Mixer, studio.Window.Tab!.Panel);
        Assert.Equal(2 * studio.Window.Tab.Document.Song.TicksPerBar, studio.Window.Tab.ArrangeScrollTick);

        Assert.False(Ask(studio, "music.close").GetProperty("open").GetBoolean());
        Assert.False(studio.Tree.IsHeld);
        Assert.Contains("closed", Refused(studio, "music.play"), StringComparison.Ordinal);
    }

    [Fact]
    public void NamesWhatThereIsWhenSomethingIsNotThere()
    {
        using var studio = new StudioHost();
        Assert.Contains("music.open", Refused(studio, "music.play"), StringComparison.Ordinal);
        SaveAdaptive(studio.SongPath("Theme"));
        Assert.Contains("Assets/Music/Theme.mfsong", Refused(studio, "music.open", """{ "song": "Thme" }"""), StringComparison.Ordinal);
        Assert.Contains("Bass", Refused(studio, "music.open", """{ "song": "Theme", "view": "track=Drums" }"""), StringComparison.Ordinal);
        Assert.Contains("pane=", Refused(studio, "music.open", """{ "view": "zoom=3" }"""), StringComparison.Ordinal);
        Assert.Contains("5:1", Refused(studio, "music.seek", """{ "to": "soon" }"""), StringComparison.Ordinal);
        Assert.Contains("Calm, Fight", Refused(studio, "music.playAdaptive", """{ "section": "Hit" }"""), StringComparison.Ordinal);
        Assert.Contains("Field, Cave", Refused(studio, "music.setParameter", """{ "name": "area", "value": "Sea" }"""), StringComparison.Ordinal);
        Assert.Contains("0 to 1", Refused(studio, "music.setParameter", """{ "name": "danger", "value": 3 }"""), StringComparison.Ordinal);
        Assert.Contains("music.playAdaptive", Refused(studio, "music.fireStinger"), StringComparison.Ordinal);
        Assert.False(studio.Window.IsDialogOpen);
    }

    [Fact]
    public void PlaysSeeksAndStops()
    {
        using var studio = new StudioHost();
        SaveAdaptive(studio.SongPath("Theme"));
        Ask(studio, "music.open", """{ "song": "Theme" }""");
        Assert.Equal("3:2", Text(Ask(studio, "music.seek", """{ "to": "3:2" }"""), "position"));
        Assert.Equal("5:1", Text(Ask(studio, "music.seek", """{ "to": 5 }"""), "position"));
        Assert.Equal("timeline", Text(Ask(studio, "music.play", """{ "from": "3:2" }"""), "playing"));
        Assert.Equal("no", Text(Ask(studio, "music.stop"), "playing"));
        var state = Ask(studio, "music.playAdaptive", """{ "section": "Fight" }""");
        Assert.Equal("adaptive", Text(state, "playing"));
        Assert.Contains("goToSection", Refused(studio, "music.seek", """{ "to": "1:1" }"""), StringComparison.Ordinal);
        Ask(studio, "music.goToSection", """{ "section": "calm" }""");
        Ask(studio, "music.fireStinger");
        Assert.Equal("Cave", Text(Ask(studio, "music.setParameter", """{ "name": "area", "value": "cave" }""").GetProperty("parameters"), "area"));
        Assert.Equal("timeline", Text(Ask(studio, "music.play"), "playing"));
        Assert.Equal("no", Text(Ask(studio, "music.stop"), "playing"));
    }

    [Fact]
    public void AnotherSongDoesNotTakeWhatIsNotSaved()
    {
        using var studio = new StudioHost();
        var tab = studio.OpenNew();
        SaveAdaptive(studio.SongPath("Other"));
        tab.Document.SetTempo(99);
        Assert.Contains("not saved", Refused(studio, "music.open", """{ "song": "Other" }"""), StringComparison.Ordinal);
        Assert.Same(tab, studio.Window.Tab);

        // What the file has is not taken either: the person is asked in the window.
        var song = SongFormat.Load(tab.FilePath).Song;
        song.Tempo = 150;
        SongFormat.Save(song, tab.FilePath);
        var state = Ask(studio, "music.reload");
        Assert.Equal(99, state.GetProperty("tempo").GetDouble());
        Assert.Contains("changed outside", Text(state, "notice"), StringComparison.Ordinal);

        tab.Document.History.Undo();
        Assert.Equal(150, Ask(studio, "music.reload").GetProperty("tempo").GetDouble());
    }
}
