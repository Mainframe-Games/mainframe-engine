extern alias DevTools;

using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Audio.Music;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using static MainframeEngine.Tests.Studio.Daw.CanvasTest;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>
/// The Sections lane under the ruler (docs/design/adaptive-music.md, "Sections lane and layers"): creating, moving
/// and resizing sections snapped to bars without overlaps, a click looping a section, markers, menus and renames; each
/// gesture one history entry.
/// </summary>
/// <remarks>Geometry: a bar is 75 dp; the ruler is 0–22, the Sections lane 22–44 (adaptive songs), the first track lane from 44.</remarks>
[Collection(nameof(SerialRmlUi))]
public sealed class SectionsLaneTests : IDisposable
{
    private const float Lane = 33; // the Sections lane's middle
    private const float BarDp = 75;
    private const long Bar = 3840;

    private readonly SongHost _host = new();
    private readonly SongTab _tab;

    public SectionsLaneTests()
    {
        var path = SongTab.CreateFile(Path.Combine(_host.Directory, "Assets", "Music", "Theme.mfsong"));
        _tab = _host.Open(path);
        Doc.EnableAdaptive();
    }

    public void Dispose() => _host.Dispose();

    private SongDocument Doc => _tab.Document;
    private SongCanvasController C => _tab.Controller;
    private SongAdaptive Adaptive => Doc.Song.Adaptive!;
    private int Entries => Doc.History.Actions.Count;

    private void Gesture(Vector2 from, Vector2 to, ToolModifiers modifiers = ToolModifiers.None)
    {
        C.Press(SongArea.Arrangement, from, modifiers);
        for (var i = 1; i <= 4; i++)
            C.Drag(Vector2.Lerp(from, to, i / 4f), modifiers);
        C.Release(to);
    }

    [Fact]
    public void TheLaneSitsUnderTheRulerOnlyForAdaptiveSongs()
    {
        Assert.Equal(SongCanvasController.RulerHeight + SongCanvasController.SectionsHeight, C.LaneY(0));
        Assert.Equal(-1, C.LaneAt(Lane));
        Assert.Equal(0, C.LaneAt(50));
        Doc.DisableAdaptive();
        Assert.Equal(SongCanvasController.RulerHeight, C.LaneY(0));
    }

    [Fact]
    public void DraggingAnEmptySpotMakesASectionSnappedToBarsAsOneEntry()
    {
        var entries = Entries;
        Gesture(new Vector2(BarDp * 1.3f, Lane), new Vector2(BarDp * 3.2f, Lane));
        var section = Assert.Single(Adaptive.Sections);
        Assert.Equal((Bar, 3 * Bar), (section.Start, section.End));
        Assert.Equal(entries + 1, Entries);
        Assert.Same(section, _tab.SelectedSection);
        Assert.Equal(section.Id, Adaptive.Start); // the first playable section starts the music

        // A click without a drag makes nothing.
        C.Press(SongArea.Arrangement, new Vector2(BarDp * 6.5f, Lane));
        C.Release(new Vector2(BarDp * 6.5f, Lane));
        Assert.Single(Adaptive.Sections);
    }

    [Fact]
    public void MovingAndResizingSnapToBarsAndStopAtNeighbours()
    {
        var a = Doc.AddSection("A", MusicSectionKind.Section, 0, 2 * Bar);
        var b = Doc.AddSection("B", MusicSectionKind.Section, 4 * Bar, 6 * Bar);
        var entries = Entries;

        // B's left edge dragged into A stops at A's end.
        Gesture(new Vector2(4 * BarDp + 2, Lane), new Vector2(BarDp * 0.6f, Lane));
        Assert.Equal((2 * Bar, 6 * Bar), (b.Start, b.End));
        Assert.Equal(entries + 1, Entries);

        // A's right edge: whole bars.
        Gesture(new Vector2(2 * BarDp - 2, Lane), new Vector2(BarDp * 1.4f, Lane));
        Assert.Equal((0L, Bar), (a.Start, a.End));

        // Moving B by three bars keeps its length.
        Gesture(new Vector2(BarDp * 3.5f, Lane), new Vector2(BarDp * 6.5f, Lane));
        Assert.Equal((5 * Bar, 9 * Bar), (b.Start, b.End));
        Doc.History.Undo();
        Assert.Equal((2 * Bar, 6 * Bar), (b.Start, b.End));
    }

    [Fact]
    public void AClickLoopsTheSectionAndADoubleClickRenamesIt()
    {
        var section = Doc.AddSection("Explore", MusicSectionKind.Section, 2 * Bar, 4 * Bar);
        C.Press(SongArea.Arrangement, new Vector2(BarDp * 3, Lane));
        C.Release(new Vector2(BarDp * 3, Lane));
        Assert.True(Doc.Song.Loop.Enabled);
        Assert.Equal((2 * Bar, 4 * Bar), (Doc.Song.Loop.Start, Doc.Song.Loop.End));

        SongSection? renamed = null;
        C.RequestRenameSection = s => renamed = s;
        C.Press(SongArea.Arrangement, new Vector2(BarDp * 3, Lane), doubleClick: true);
        C.Release(new Vector2(BarDp * 3, Lane));
        Assert.Same(section, renamed);
    }

    [Fact]
    public void MarkersMoveByDragAndAltClickMakesThemExits()
    {
        Doc.AddSection("Explore", MusicSectionKind.Section, 0, 4 * Bar);
        var marker = Doc.AddMarker("drop", 2 * Bar);
        var entries = Entries;
        Gesture(new Vector2(2 * BarDp, Lane), new Vector2(3 * BarDp, Lane));
        Assert.Equal(3 * Bar, marker.Tick);
        Assert.Equal(entries + 1, Entries);

        C.Press(SongArea.Arrangement, new Vector2(3 * BarDp, Lane), ToolModifiers.Alt);
        C.Release(new Vector2(3 * BarDp, Lane));
        Assert.True(marker.Exit);
    }

    [Fact]
    public void ARightClickInTheLaneAsksForItsMenu()
    {
        var section = Doc.AddSection("Explore", MusicSectionKind.Section, 0, 4 * Bar);
        (SongSection? Section, SongMarker? Marker, long Tick)? asked = null;
        C.RequestSectionMenu = (s, m, tick, _) => asked = (s, m, tick);
        Assert.True(C.ContextMenu(new Vector2(BarDp * 2, Lane)));
        Assert.Same(section, asked!.Value.Section);
        Assert.Equal(2 * Bar, asked.Value.Tick);
        Assert.False(C.ContextMenu(new Vector2(BarDp * 2, 60))); // a track lane: not this menu
    }

    [Fact]
    public void ShiftSpaceIsAdaptivePlayAndTheMusicKeysAreBound()
    {
        Assert.Equal("music.adaptive", DawWindow.CommandOf(Key.A, ToolModifiers.None));
        Assert.Equal("song.fire_stinger", DawWindow.CommandOf(Key.T, ToolModifiers.None));
        Assert.Equal("song.bake", DawWindow.CommandOf(Key.B, ToolModifiers.Command));
        Assert.True(C.Key(Key.Space, ToolModifiers.Shift)); // handled (no playable section: nothing starts)
        Assert.False(_tab.Player.IsAdaptive);
    }
}

/// <summary>The Adaptive tab, the layer chips and the toolbar's Bake button in the headless studio.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class AdaptivePanelTests
{
    private static (StudioHost Studio, SongTab Tab) Open()
    {
        var studio = new StudioHost();
        var path = SongTab.CreateFile(Path.Combine(studio.Directory, "Assets", "Music", "Theme.mfsong"));
        studio.Window.OpenSong(path);
        studio.Tick(3);
        return (studio, studio.Window.Tab!);
    }

    private static string Adaptive(StudioHost studio) => studio.Window.SongPanel.Document.GetElementById("song-adaptive").InnerRml;

    [Fact]
    public void TheAdaptiveTabOffersMakeAdaptiveThenListsTheSong()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            studio.Window.Execute("music.adaptive");
            studio.Tick(2);
            Assert.True(studio.Window.Settings is { ShowBrowser: true, AdaptiveTab: true });
            Assert.Contains("Make Adaptive", Adaptive(studio), StringComparison.Ordinal);

            studio.Window.Execute("song.make_adaptive");
            SongAdaptiveDemo.Build(tab.Document);
            studio.Tick(3);
            var html = Adaptive(studio);
            foreach (var expected in (string[])["Parameters", "intensity", "Perc", "low-pass", "when area = Combat", "next bar", "section end", "Hit", "None: the song is ready to bake"])
                Assert.Contains(expected, html, StringComparison.Ordinal);
            Assert.Empty(studio.RmlMessages);

            // F switches to the Browser; again hides it; A brings the Adaptive tab back.
            studio.Window.Execute("music.browser");
            Assert.True(studio.Window.Settings is { ShowBrowser: true, AdaptiveTab: false });
            studio.Window.Execute("music.browser");
            Assert.False(studio.Window.Settings.ShowBrowser);
            studio.Window.Execute("music.adaptive");
            Assert.True(studio.Window.Settings is { ShowBrowser: true, AdaptiveTab: true });
        }
    }

    [Fact]
    public void TheRuleThatWouldFireNowIsHighlighted()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            SongAdaptiveDemo.Build(tab.Document);
            studio.Window.ShowRightTab(adaptive: true);
            tab.SelectSection(tab.Document.Song.Adaptive!.FindSection("s2")); // Explore
            studio.Tick(3);
            var document = studio.Window.SongPanel.Document;
            Assert.False(document.GetElementById("ad-rule-0").IsClassSet("firing")); // area is Calm

            tab.Auditions["area"] = 1; // Combat
            tab.Touch();
            studio.Tick(2);
            Assert.True(document.GetElementById("ad-rule-0").IsClassSet("firing"));
        }
    }

    [Fact]
    public void SteadyFramesWithTheAdaptiveTabAllocateNothing()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            tab.SelectClip(null, null);
            SongAdaptiveDemo.Build(tab.Document);
            tab.SelectSection(tab.Document.Song.Adaptive!.Sections[1]);
            studio.Window.ShowRightTab(adaptive: true);
            studio.Window.SetPane(SongBottomPanel.Mixer);
            studio.Tick(2);
            tab.Player.Engine.Process(new float[SongEngine.BlockFrames * 2]); // the snapshot (and its plan) in place, as with an audio device
            studio.Tick(30);
            Assert.Equal(0, AllocationGate.SmallestWindow(() => studio.Tick(100)));

            // The arrangement's Sections lane: drawn every frame.
            var canvas = tab.Arrangement;
            canvas.ViewSize = new Vector2(1000, 400);
            for (var i = 0; i < 5; i++)
                Draw(canvas);
            Assert.Equal(0, AllocationGate.SmallestWindow(() =>
            {
                for (var i = 0; i < 20; i++)
                    Draw(canvas);
            }));
        }
    }

    [Fact]
    public void TrackHeadersShowTheirLayerAndTheToolbarBakes()
    {
        var (studio, tab) = Open();
        using (studio)
        {
            var panel = studio.Window.SongPanel.Document;
            studio.Tick(2);
            Assert.Equal("Render", studio.Window.Bar.Document.GetElementById("song-render-label").InnerRml);

            SongAdaptiveDemo.Build(tab.Document);
            studio.Tick(3);
            var chips = panel.AsElement().QuerySelectorAll(".track .layer-chip");
            Assert.Equal(["Main", "Perc", "Combat"], chips.Select(c => c.InnerRml));
            Assert.Equal("Bake", studio.Window.Bar.Document.GetElementById("song-render-label").InnerRml);
            Assert.Equal("song.bake", studio.Window.Bar.Document.GetElementById("song-render").GetAttribute("data-command"));
            Assert.Empty(studio.RmlMessages);
        }
    }
}
