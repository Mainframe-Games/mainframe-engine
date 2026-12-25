extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>The panes of the window, and the keys that act on the song.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class DawPanesTests
{
    private static (StudioHost Studio, SongTab Tab) Open()
    {
        var studio = new StudioHost();
        var path = SongTab.CreateFile(Path.Combine(studio.Directory, "Assets", "Music", "Theme.mfsong"));
        studio.Window.OpenSong(path);
        studio.Tick(3);
        return (studio, studio.Window.Tab!);
    }

    [Fact]
    public void TabKeysComeFirstAndSaveAndUndoActOnTheSong()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            studio.Key(Key.L);
            Assert.True(tab.Document.Song.Loop.Enabled);
            Assert.True(tab.IsDirty);
            studio.Key(Key.Z, Key.ControlLeft);
            Assert.False(tab.Document.Song.Loop.Enabled);
            studio.Key(Key.Z, Key.ControlLeft, Key.ShiftLeft);
            Assert.True(tab.Document.Song.Loop.Enabled);

            studio.Key(Key.S, Key.ControlLeft);
            Assert.False(tab.IsDirty);
            Assert.True(SongFormat.Load(tab.FilePath!).Song.Loop.Enabled);
        }
    }

    [Fact]
    public void PAndXShowOneBottomPaneAndTheOpenOnesKeyHidesIt()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var w = studio.Window;
            Assert.Equal(SongBottomPanel.PianoRoll, tab.Panel);
            var withPane = w.SongPanel.ArrangeRect.Height;

            studio.Key(Key.X);
            studio.Tick(2);
            Assert.Equal(SongBottomPanel.Mixer, tab.Panel);
            Assert.Equal(SongBottomPanel.Mixer, w.Settings.Pane);
            Assert.Equal(default, w.SongPanel.RollRect);
            Assert.Contains(w.MenuItems("view"), i => i.Command == "song.mixer" && i.Css == "current");

            studio.Key(Key.X); // the open pane's key hides it: the tracks fill the view
            studio.Tick(2);
            Assert.Equal(SongBottomPanel.None, tab.Panel);
            Assert.Equal(default, w.SongPanel.RollRect);
            Assert.True(w.SongPanel.ArrangeRect.Height > withPane + 100);
            Assert.DoesNotContain(w.MenuItems("view"), i => i.Css == "current");
            Assert.Equal(SongBottomPanel.None, DawSettings.Load(studio.SettingsPath).Pane);

            studio.Key(Key.P);
            studio.Tick(2);
            Assert.Equal(SongBottomPanel.PianoRoll, tab.Panel);
            Assert.True(w.SongPanel.RollRect.Height > 50);
            studio.Key(Key.P);
            studio.Tick(2);
            Assert.Equal(SongBottomPanel.None, tab.Panel);

            // The pane is global: another song opens with none, and the Hide button's command works on it too.
            var other = SongTab.CreateFile(Path.Combine(studio.Directory, "Assets", "Music", "Other.mfsong"));
            w.OpenSong(other);
            studio.Tick(3);
            var second = Assert.IsType<SongTab>(w.Tab);
            Assert.NotSame(tab, second);
            Assert.Equal(SongBottomPanel.None, second.Panel);
            w.Execute("song.mixer");
            w.Execute("song.hide_pane");
            Assert.Equal(SongBottomPanel.None, second.Panel);
            Assert.Empty(studio.RmlMessages);
        }
    }

    [Fact]
    public void MAndSMuteAndSoloTheSelectedTrackAsOneUndoStepEach()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var track = tab.Document.Song.Tracks[0];
            tab.SelectClip(track, null);
            studio.Key(Key.M);
            Assert.True(track.Mute);
            studio.Key(Key.S);
            Assert.True(track.Solo);
            Assert.Equal(SongBottomPanel.PianoRoll, tab.Panel); // M no longer switches to the mixer
            studio.Key(Key.Z, Key.ControlLeft);
            Assert.False(track.Solo);
            Assert.True(track.Mute);
            studio.Key(Key.M);
            Assert.False(track.Mute);
            Assert.Contains(studio.Window.MenuItems("song"), i => i.Command == "song.solo_track" && i.Enabled);
        }
    }

    [Fact]
    public void ThePaneSplitterIsClampedAndTheHeightPersists()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var w = studio.Window;
            var panel = w.SongPanel;
            Assert.Equal(300, panel.RollRect.Height, 1.0);

            panel.DragPaneSplitter(0); // to the top: the tracks keep their minimum
            studio.Tick(2);
            Assert.Equal(w.PaneHeight, w.Settings.PaneHeight);
            Assert.Equal(w.PaneHeight, panel.RollRect.Height, 1.0);
            Assert.True(panel.ArrangeRect.Height >= DawSettings.MinTracksHeight - 1);

            panel.DragPaneSplitter(100_000); // to the bottom: the pane keeps its minimum
            studio.Tick(2);
            Assert.Equal(DawSettings.MinPaneHeight, panel.RollRect.Height, 1.0);

            var bottom = panel.RollRect.Bottom;
            panel.DragPaneSplitter(bottom - 250 - DawSettings.SplitterSize * 0.5f - DawSettings.PaneHeaderHeight);
            studio.Tick(2);
            Assert.Equal(250, w.Settings.PaneHeight, 0.5);
            Assert.Equal(250, panel.RollRect.Height, 1.0);

            w.SaveSettings(); // the splitter's dragend
            Assert.Equal(250, DawSettings.Load(studio.SettingsPath).PaneHeight, 0.5);
        }
    }
}
