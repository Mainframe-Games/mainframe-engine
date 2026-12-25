extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>Music mode's Browser (songs and plugins) and the mixer's insert slots, in the headless studio.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class MusicBrowserTests
{
    private static (StudioHost Studio, SongTab Tab) Open()
    {
        var studio = new StudioHost();
        var music = Path.Combine(studio.Directory, "Assets", "Music");
        SongTab.CreateFile(Path.Combine(music, "Other.mfsong"));
        var path = SongTab.CreateFile(Path.Combine(music, "Theme.mfsong"));
        studio.Window.OpenSong(path);
        studio.Tick(3);
        return (studio, studio.Window.Tab!);
    }

    private static int Row(SongBrowser browser, string id)
    {
        var index = browser.Ids.ToList().IndexOf(id);
        Assert.True(index >= 0, $"no row '{id}'");
        return index;
    }

    private static string Html(StudioHost studio, string id) => studio.Window.SongPanel.Document.GetElementById(id).InnerRml;

    [Fact]
    public void FTogglesTheBrowserWhichListsTheSongsAndEveryPlugin()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var browser = studio.Window.SongPanel.Browser;
            Assert.False(studio.Window.Settings.ShowBrowser);
            studio.Key(Key.F);
            studio.Tick(2);
            Assert.True(studio.Window.Settings.ShowBrowser);
            Assert.False(studio.Window.SongPanel.Document.GetElementById("song-browser").IsClassSet("hidden"));
            Assert.Empty(studio.RmlMessages);

            var theme = Row(browser, "song:" + tab.FilePath);
            Assert.True(browser.Rows[theme].Current);
            Row(browser, "song:" + Path.Combine(Path.GetDirectoryName(tab.FilePath)!, "Other.mfsong"));
            foreach (var info in BuiltinEffects.All)
                Row(browser, "fx:" + info.Id);
            Assert.Contains("Channel EQ", Html(studio, "song-browser-list"), StringComparison.Ordinal);

            browser.Search = "comp";
            studio.Tick(1);
            Assert.Contains("fx:compressor", browser.Ids);
            Assert.DoesNotContain("fx:eq", browser.Ids);
            Assert.DoesNotContain(browser.Ids, id => id.StartsWith("song:", StringComparison.Ordinal));
            browser.Search = "";
            studio.Tick(1);

            browser.Click(Row(browser, "fx:Dynamics")); // collapses, saved with the layout
            studio.Tick(1);
            Assert.DoesNotContain("fx:compressor", browser.Ids);
            Assert.Contains("fx:Dynamics", studio.Window.Settings.BrowserCollapsed!);

            browser.Click(Row(browser, "song:" + Path.Combine(Path.GetDirectoryName(tab.FilePath)!, "Other.mfsong")));
            studio.Tick(2);
            Assert.EndsWith("Other.mfsong", studio.Window.Tab!.FilePath, StringComparison.Ordinal);

            studio.Key(Key.F);
            studio.Tick(1);
            Assert.False(studio.Window.Settings.ShowBrowser);
        }
    }

    [Fact]
    public void ADoubleClickAddsToTheSelectedTrackAndOpensTheWindow()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var browser = studio.Window.SongPanel.Browser;
            studio.Window.Execute("music.browser");
            studio.Tick(2);
            var track = tab.Document.Song.Tracks[0];
            tab.SelectClip(track, null);
            browser.DoubleClick(Row(browser, "fx:reverb"));
            Assert.Equal("reverb", Assert.Single(track.Inserts).Builtin);
            Assert.Same(track.Inserts[0], studio.Window.PluginWindow.Insert);
            tab.Document.History.Undo();
            Assert.Empty(track.Inserts);
        }
    }

    [Fact]
    public void DroppingAPluginOnAHeaderStripSlotOrTheMasterAppliesIt()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var browser = studio.Window.SongPanel.Browser;
            var song = tab.Document.Song;
            var track = song.Tracks[0];
            Assert.True(browser.Drop("track:0", "fx:eq"));
            Assert.True(browser.Drop("strip:0", "fx:compressor"));
            Assert.Equal(["eq", "compressor"], track.Inserts.Select(i => i.Builtin));
            Assert.True(browser.Drop("slot:0:0", "fx:filter")); // replaces the EQ
            Assert.Equal(["filter", "compressor"], track.Inserts.Select(i => i.Builtin));
            Assert.True(browser.Drop("master", "fx:limiter"));
            Assert.True(browser.Drop("mslot:0", "fx:utility"));
            Assert.Equal("utility", Assert.Single(song.Master.Inserts).Builtin);
            Assert.False(browser.Drop("slot:0:9", "fx:eq"));
            Assert.False(browser.Drop("track:0", "fx:no-such-effect"));
            Assert.False(browser.Drop("strip:0"));      // nothing dragged

        }
    }

    [Fact]
    public void TheMixerShowsASlotPerInsertWithItsState()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            studio.Window.SetPane(SongBottomPanel.Mixer);
            var track = tab.Document.Song.Tracks[0];
            tab.Document.AddBuiltinInsert(track, "eq");
            var delay = tab.Document.AddBuiltinInsert(track, "delay");
            tab.Document.SetInsertBypass(delay, true);
            tab.Document.AddBuiltinInsert(null, "limiter");
            track.Inserts.Add(new PluginInsert { Builtin = "from-the-future" });
            tab.Document.SetTrackMute(track, false); // a version bump after the direct add
            studio.Tick(3);

            var mixer = Html(studio, "song-mixer");
            Assert.Contains("Channel EQ", mixer, StringComparison.Ordinal);
            Assert.Contains("Beat Delay", mixer, StringComparison.Ordinal);
            Assert.Contains("Limiter", mixer, StringComparison.Ordinal);
            Assert.Contains("Unknown effect (from-the-future)", mixer, StringComparison.Ordinal);
            Assert.Contains("bypassed", mixer, StringComparison.Ordinal);
            Assert.Contains("missing", mixer, StringComparison.Ordinal);
            Assert.Empty(studio.RmlMessages);
        }
    }
}
