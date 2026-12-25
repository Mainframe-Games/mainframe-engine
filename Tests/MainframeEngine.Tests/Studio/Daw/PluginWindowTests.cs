extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>The built-in effect window without a GPU: opening, following edits and undo, closing with its insert.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class PluginWindowTests
{
    private static (StudioHost Studio, SongTab Tab, SongTrack Track) Open()
    {
        var studio = new StudioHost();
        var path = SongTab.CreateFile(Path.Combine(studio.Directory, "Assets", "Music", "Theme.mfsong"));
        studio.Window.OpenSong(path);
        studio.Tick(3);
        var tab = studio.Window.Tab!;
        var track = tab.Document.AddTrack(SongTrackKind.Instrument, "Lead");
        return (studio, tab, track);
    }

    private static string Text(StudioHost studio, string id) =>
        studio.Window.PluginWindow.Document.GetElementById(id).InnerRml;

    [Fact]
    public void TheWindowShowsTheEffectsParametersAndFollowsEditsAndUndo()
    {
        var (studio, tab, track) = Open();
        using (studio)
        {
            var insert = tab.Document.AddBuiltinInsert(track, "compressor");
            var window = studio.Window.PluginWindow;
            window.Open(tab, track, insert);
            studio.Tick(2);
            Assert.True(window.Visible);
            Assert.Equal("compressor", window.Info!.Id);
            Assert.Contains("Compressor — Lead — Theme", Text(studio, "pw-name"), StringComparison.Ordinal);
            Assert.Equal("-18.0 dB", Text(studio, "kv-0"));
            Assert.Empty(studio.RmlMessages);

            tab.Document.SetInsertParam(insert, "threshold", -24);
            studio.Tick(1);
            Assert.Equal("-24.0 dB", Text(studio, "kv-0"));
            tab.Document.History.Undo();
            studio.Tick(1);
            Assert.Equal("-18.0 dB", Text(studio, "kv-0"));

            tab.Document.History.Undo(); // the insert goes: so does its window
            studio.Tick(1);
            Assert.False(window.IsOpen);
            Assert.False(window.Visible);
        }
    }

    [Fact]
    public void TheEqWindowDrawsItsCurveAndTheDelayShowsItsTime()
    {
        var (studio, tab, track) = Open();
        using (studio)
        {
            var window = studio.Window.PluginWindow;
            window.Open(tab, track, tab.Document.AddBuiltinInsert(track, "eq"));
            studio.Tick(3);
            Assert.False(studio.Window.PluginWindow.Document.GetElementById("pw-graph").IsClassSet("hidden"));
            Assert.Empty(studio.RmlMessages);

            window.Open(tab, null, tab.Document.AddBuiltinInsert(null, "delay"));
            studio.Tick(2);
            Assert.Equal("1/8 dotted · 375.0 ms at 120 BPM", Text(studio, "pw-readout"));
            tab.Document.SetTempo(100);
            studio.Tick(1);
            Assert.Equal("1/8 dotted · 450.0 ms at 100 BPM", Text(studio, "pw-readout"));
        }
    }

    [Fact]
    public void AnotherSongClosesTheWindow()
    {
        var (studio, tab, track) = Open();
        using (studio)
        {
            var window = studio.Window.PluginWindow;
            window.Open(tab, track, tab.Document.AddBuiltinInsert(track, "reverb"));
            studio.Tick(2);
            Assert.True(window.IsOpen);
            tab.Document.Save();
            studio.OpenNew("Other");
            studio.Tick(2);
            Assert.False(window.IsOpen);
        }
    }

    [Fact]
    public void AKnobDragIsOneUndoStepAndAHandleDragMovesItsBand()
    {
        var (studio, tab, track) = Open();
        using (studio)
        {
            var window = studio.Window.PluginWindow;
            var eq = tab.Document.AddBuiltinInsert(track, "eq");
            window.Open(tab, track, eq);
            studio.Tick(3);
            var steps = tab.Document.History.Position;

            var gain = EqEffect.Definition.IndexOf("peak2Gain");
            window.BeginKnob(gain);
            for (var dp = 10; dp <= 50; dp += 10)
                window.DragKnob(dp, fine: false);
            window.EndDrag();
            Assert.Equal(48f * 50 / 200, eq.Params!["peak2Gain"], 2); // a quarter of the way up a ±24 dB knob
            Assert.Equal(steps + 1, tab.Document.History.Position);

            window.BeginBand(3); // Band 2
            var graph = window.Graph!;
            window.DragBand(new System.Numerics.Vector2(graph.X(2000), graph.Y(-6)));
            window.DragBand(new System.Numerics.Vector2(graph.X(3000), graph.Y(-9)));
            window.EndDrag();
            Assert.InRange(eq.Params["peak2Freq"], 2950, 3050);
            Assert.Equal(-9, eq.Params["peak2Gain"], 1);
            Assert.Equal(steps + 2, tab.Document.History.Position);
            tab.Document.History.Undo();
            Assert.Equal(800, eq.Params["peak2Freq"]);
        }
    }
}
