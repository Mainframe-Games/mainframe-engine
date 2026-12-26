extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>Studio over a game (docs/audio/daw.md, issue #387): it opens without a scene, holds the game, and asks before a song is lost.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class MusicOpenTests
{
    [Fact]
    public void OpensSongWithoutScene()
    {
        using var studio = new StudioHost(isOpen: false);
        var path = SongTab.CreateFile(studio.SongPath("Theme"));
        studio.Tool.OpenSong("Assets/Music/Theme.mfsong"); // as --music has it
        studio.Tick(3);

        Assert.Null(studio.Tree.CurrentScenePath);
        Assert.Same(studio.Tool, studio.Tree.OpenTool);
        Assert.Equal(path, studio.Window.Tab!.FilePath);
        Assert.True(studio.Window.SongPanel.ArrangeRect.Width > 500);
        Assert.True(studio.Window.SongPanel.RollRect.Height > 50);
        Assert.False(studio.Window.SynthWindow.Visible);
        Assert.Empty(studio.RmlMessages);
    }

    [Fact]
    public void TheGameStandsStillWhileItIsOpenAndGoesOnAfterwards()
    {
        using var studio = new StudioHost(isOpen: false);
        var gameFiles = AssetDatabase.Current;
        studio.Tool.Open();
        studio.Tick();
        Assert.True(studio.Tree.IsHeld);
        Assert.Equal(MouseMode.Visible, studio.Tree.Input.MouseModeOverride);
        Assert.Equal(studio.Directory, AssetDatabase.Current.ProjectRoot);

        studio.Key(Key.Escape);
        studio.Tick();
        Assert.False(studio.Tool.IsOpen);
        Assert.False(studio.Tree.IsHeld);
        Assert.Null(studio.Tree.Input.MouseModeOverride);
        Assert.Same(gameFiles, AssetDatabase.Current);
        Assert.False(studio.Window.IsShown);
    }

    [Fact]
    public void EscapeClosesTheWindowsFirstAndTheSongStaysOpen()
    {
        using var studio = new StudioHost();
        var tab = studio.OpenNew();
        tab.Document.SetTempo(140);
        studio.Window.PluginWindow.Open(tab, null, tab.Document.AddBuiltinInsert(null, "reverb"));
        studio.Tick();
        studio.Key(Key.Escape);
        Assert.False(studio.Window.PluginWindow.IsOpen);
        Assert.True(studio.Tool.IsOpen);

        studio.Key(Key.Escape);
        studio.Tick();
        Assert.False(studio.Tool.IsOpen);
        Assert.Same(tab, studio.Window.Tab);
        Assert.True(tab.IsDirty);

        studio.Tool.Open();
        studio.Tick(2);
        Assert.Same(tab, studio.Window.Tab);
        Assert.Equal("140", studio.Window.Bar.Document.GetElementById("song-tempo").Value);
    }

    [Fact]
    public void EditModeAndStudioAreNotOpenTogether()
    {
        using var studio = new StudioHost();
        var edit = new EditMode(studio.Tree);
        studio.Tree.Tool = edit;
        edit.Open();
        Assert.False(studio.Tool.IsOpen);
        Assert.Same(edit, studio.Tree.OpenTool);
        Assert.True(studio.Tree.IsHeld);

        edit.RequestStudio();
        studio.Tick(2);
        Assert.False(edit.IsOpen);
        Assert.Same(studio.Tool, studio.Tree.OpenTool);

        studio.Tool.Close();
        Assert.Null(studio.Tree.OpenTool);
        Assert.False(studio.Tree.IsHeld);
        edit.Dispose();
    }

    [Theory]
    [InlineData(0, true)] // Save
    [InlineData(1, false)] // Don't Save
    public void QuittingAsksAboutASongThatIsNotSaved(int answer, bool isSaved)
    {
        using var studio = new StudioHost();
        var quits = 0;
        studio.Tree.QuitRequested += _ => quits++;
        var tab = studio.OpenNew();
        Assert.True(studio.Tree.ToolsMayQuit());

        tab.Document.SetTempo(140);
        studio.Tool.Close();
        Assert.False(studio.Tree.ToolsMayQuit());
        Assert.False(studio.Tree.ToolsMayQuit()); // SDL tells of a click on the window's button twice
        Assert.True(studio.Tool.IsOpen);
        studio.Tick();
        Assert.True(studio.Window.IsDialogOpen);

        studio.Window.Message.Answer(answer);
        Assert.Equal(1, quits);
        Assert.True(studio.Tree.ToolsMayQuit());
        Assert.Equal(isSaved ? 140 : 120, SongFormat.Load(tab.FilePath).Song.Tempo);
    }

    [Fact]
    public void ACancelledQuestionIsAskedAgain()
    {
        using var studio = new StudioHost();
        studio.OpenNew().Document.SetTempo(140);
        Assert.False(studio.Tree.ToolsMayQuit());
        studio.Tick();
        studio.Window.Message.Answer(2);
        studio.Tick();
        Assert.False(studio.Tree.ToolsMayQuit());
        studio.Tick();
        Assert.True(studio.Tree.ToolsMayQuit()); // it is on the screen, and the window is closed again: that is meant
    }
}

/// <summary>The window of Studio: the bar, the menus, the keys and which song is open.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class DawWindowTests : IDisposable
{
    private readonly StudioHost _studio = new();

    public void Dispose() => _studio.Dispose();

    private DawWindow W => _studio.Window;

    private bool BarHas(string id, string css) => W.Bar.Document.GetElementById(id).IsClassSet(css);

    private string BarText(string id) => W.Bar.Document.GetElementById(id).InnerRml;

    [Fact]
    public void TheBarShowsTheSong()
    {
        Assert.True(BarHas("song-play", "disabled")); // no song yet
        Assert.True(BarHas("song-pos", "empty"));
        var tab = _studio.OpenNew();
        Assert.False(BarHas("song-play", "disabled"));
        Assert.False(BarHas("song-pos", "empty"));
        Assert.Equal("001.1.000", BarText("song-pos"));
        Assert.Equal("120", W.Bar.Document.GetElementById("song-tempo").Value);
        Assert.Equal("4 / 4", BarText("song-sig"));
        Assert.Equal("Theme", BarText("song-name"));
        Assert.False(BarHas("song-loop", "active"));

        _studio.Key(Key.L); // the song's own key
        Assert.True(tab.Document.Song.Loop.Enabled);
        Assert.True(BarHas("song-loop", "active"));
        Assert.Equal("Theme*", BarText("song-name"));

        W.Execute("song.loop");
        _studio.Tick();
        Assert.False(tab.Document.Song.Loop.Enabled);
        Assert.False(BarHas("song-loop", "active"));

        tab.Document.SetTempo(96, "test");
        _studio.Tick();
        Assert.Equal("96", W.Bar.Document.GetElementById("song-tempo").Value);
        Assert.Empty(_studio.RmlMessages);
    }

    [Fact]
    public void WithoutASongTheProjectsSongsAreListedNewestFirst()
    {
        var older = SongTab.CreateFile(_studio.SongPath("Older"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-1));
        var newer = SongTab.CreateFile(_studio.SongPath("Sub/Newer"));
        W.SongPanel.InvalidateRecent();
        _studio.Tick(3);
        Assert.Null(W.Tab);
        Assert.Equal(default, W.SongPanel.ArrangeRect);
        Assert.Equal([newer, older], W.SongPanel.RecentSongs);
        Assert.Contains(W.MenuItems("file"), static i => i is { Command: "song.recent:1", Label: "Older" });

        W.Execute("song.recent:1");
        _studio.Tick(3);
        Assert.Equal(older, W.Tab!.FilePath);
    }

    [Fact]
    public void AnotherSongTakesThePlaceOfTheOpenOneOnceThatIsSaved()
    {
        var first = _studio.OpenNew("First");
        var second = SongTab.CreateFile(_studio.SongPath("Second"));
        first.Document.SetTempo(140);

        W.OpenSong(second);
        Assert.Same(first, W.Tab);
        Assert.Contains("First", W.Message.Current!.Message, StringComparison.Ordinal);
        W.Message.Answer(2); // Cancel
        Assert.Same(first, W.Tab);

        W.OpenSong(second);
        W.Message.Answer(0); // Save
        _studio.Tick(2);
        Assert.Equal(second, W.Tab!.FilePath);
        Assert.Equal(140, SongFormat.Load(first.FilePath).Song.Tempo);

        var tab = W.Tab;
        W.OpenSong(second); // it is open
        Assert.Same(tab, W.Tab);
        Assert.Empty(_studio.RmlMessages);
    }

    [Fact]
    public void ASongThatDoesNotLoadLeavesTheOpenOne()
    {
        var tab = _studio.OpenNew();
        var broken = _studio.SongPath("Broken");
        File.WriteAllText(broken, "{ not json");
        W.OpenSong(broken);
        Assert.Same(tab, W.Tab);
        Assert.Contains("Broken.mfsong", W.Message.Current!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAsMovesTheTabToANewSongWithItsOwnUid()
    {
        var tab = _studio.OpenNew();
        var uid = tab.Document.Song.Uid;
        Assert.True(W.Save(Path.Combine(Path.GetDirectoryName(tab.FilePath)!, "Copy")));
        Assert.EndsWith("Copy.mfsong", tab.FilePath, StringComparison.Ordinal);
        Assert.True(File.Exists(tab.FilePath));
        Assert.NotEqual(uid, tab.Document.Song.Uid);
        Assert.False(tab.IsDirty);
        Assert.True(File.Exists(_studio.SongPath("Theme")));
    }

    [Fact]
    public void CommandsWithoutASongDoNothing()
    {
        foreach (var command in new[] { "song.play", "song.render", "song.signature", "song.snap", "song.quantize", "song.add_audio_track", "song.bake", "file.save", "edit.undo" })
            W.Execute(command);
        _studio.Key(Key.Space);
        _studio.Tick();
        Assert.False(W.Popup.Visible);
        Assert.False(W.Message.Visible);
    }

    [Fact]
    public void EveryMenuOpensUnderItsButtonWithIconsThatThereAre()
    {
        _studio.OpenNew();
        foreach (var menu in new[] { "file", "edit", "view", "song" })
        {
            W.Execute(menu + ".menu");
            _studio.Tick(2);
            Assert.True(W.Popup.Visible, menu);
            W.Popup.Close();
        }

        W.Execute("song.add_audio_track");
        Assert.Equal(2, W.Tab!.Document.Song.Tracks.Count);
        Assert.Equal(SongTrackKind.Audio, W.Tab.SelectedTrack?.Kind);
        Assert.Empty(_studio.RmlMessages);
    }

    [Fact]
    public void TheMouseEditsTheSongOnTheCanvas()
    {
        var tab = _studio.OpenNew();
        var area = W.SongPanel.ArrangeRect;
        var at = new System.Numerics.Vector2(area.X + 200f, area.Y + 40f); // the third bar of the first track
        for (var i = 0; i < 2; i++)
        {
            _studio.Send(new InputEventMouseMotion { Position = at });
            _studio.Send(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = at });
            _studio.Send(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = at });
        }

        var clip = Assert.IsType<MidiClip>(Assert.Single(tab.Document.Song.Tracks[0].Clips));
        Assert.Equal(7680L, clip.Start);
        Assert.Same(clip, tab.SelectedClip);
    }

    [Fact]
    public void AButtonTakesTheFirstClickAfterOneOnTheCanvas()
    {
        var tab = _studio.OpenNew();
        W.SetPane(SongBottomPanel.PianoRoll);
        _studio.Tick(2);
        var tracks = W.SongPanel.ArrangeRect;
        var mixer = W.SongPanel.Document.QuerySelector("#song-show-mixer").Bounds;
        Click(new System.Numerics.Vector2(tracks.X + 200f, tracks.Y + 40f));
        Click(new System.Numerics.Vector2(mixer.X + (mixer.Width / 2f), mixer.Y + (mixer.Height / 2f)));
        Assert.Equal(SongBottomPanel.Mixer, tab.Panel);

        void Click(System.Numerics.Vector2 at)
        {
            _studio.Send(new InputEventMouseMotion { Position = at });
            _studio.Tick();
            _studio.Send(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = at });
            _studio.Send(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = at });
            _studio.Tick();
        }
    }

    [Fact]
    public void WhereThePanelsAreIsRemembered()
    {
        W.ShowRightTab(adaptive: true);
        W.SetPane(SongBottomPanel.Mixer);
        var settings = DawSettings.Load(_studio.SettingsPath);
        Assert.True(settings is { ShowBrowser: true, AdaptiveTab: true, Pane: SongBottomPanel.Mixer });

        File.WriteAllText(_studio.SettingsPath, "nonsense");
        Assert.Equal(new DawSettings().PaneHeight, DawSettings.Load(_studio.SettingsPath).PaneHeight);
    }

    [Fact]
    public void KeysStandForCommands()
    {
        const ToolModifiers ctrl = ToolModifiers.Command, none = ToolModifiers.None;
        foreach (var (key, modifiers, command) in new (Key, ToolModifiers, string?)[]
                 {
                     (Key.N, ctrl, "file.new_song"), (Key.O, ctrl, "file.open"), (Key.S, ctrl, "file.save"), (Key.S, ctrl | ToolModifiers.Shift, "file.save_as"),
                     (Key.Z, ctrl | ToolModifiers.Shift, "edit.redo"), (Key.E, ctrl, "song.render"), (Key.P, none, "song.piano_roll"), (Key.F, none, "music.browser"),
                     (Key.X, none, "song.mixer"), (Key.M, none, "song.mute_track"), (Key.S, none, "song.solo_track"), (Key.S, ToolModifiers.Shift, null), (Key.W, none, null), (Key.F5, none, null),
                 })
            Assert.Equal(command, DawWindow.CommandOf(key, modifiers));
    }
}
