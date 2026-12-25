using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>Studio over an empty game (issue #387), with a song of a project in the temp folder.</summary>
/// <param name="host">The command line.</param>
/// <param name="show"><c>empty</c>: no song. <c>song</c>: a clip of eight notes in the piano roll. <c>adaptive</c> and <c>curves</c>: the song made adaptive, with the mixer or the curves.
/// <c>osc</c>, <c>matrix</c>, <c>fx</c>: a page of the window of its synth. <c>plugin</c>: the window of an effect.</param>
public sealed class StudioScene(HostOptions host, string show) : RenderTestGame(host)
{
    private const int OpenFrame = 3;

    private StudioTool? _studio;

    protected override void LoadScene() => Show(new Node3D { Name = "Root" });

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount == OpenFrame)
            Open();
        else if (gameTime.FrameCount == OpenFrame + 2 && show == "curves")
            _studio!.Window!.SongPanel.Adaptive.EditTransition(0); // after its first frame with the song, which closes it
    }

    private void Open()
    {
        var project = Path.Combine(Path.GetTempPath(), "mainframe-render-tests", "studio-" + show);
        if (Directory.Exists(project))
            Directory.Delete(project, recursive: true);
        Tree.Studio = _studio = new StudioTool(Tree, Directory.CreateDirectory(project).FullName, settingsPath: null);
        _studio.Open();
        if (show == "empty")
            return;

        var window = _studio.Window!;
        window.CreateSong(Path.Combine(project, "Assets", "Music", "Golden.mfsong"));
        if (window.Tab is not { } tab)
        {
            Fail("The song was not opened.");
            return;
        }

        var track = tab.Document.Song.Tracks[0];
        Write(tab, track);
        switch (show)
        {
            case "adaptive" or "curves":
                tab.SelectClip(null, null);
                SongAdaptiveDemo.Build(tab.Document);
                window.ShowRightTab(adaptive: true);
                window.SetPane(show == "curves" ? SongBottomPanel.Curves : SongBottomPanel.Mixer);
                if (show == "curves")
                    tab.SelectCurve(tab.Document.Song.Adaptive!.Curves[1]);
                else
                    tab.SelectSection(tab.Document.Song.Adaptive!.Sections[1]);
                break;
            case "osc" or "matrix" or "fx":
                SetSynth(tab.Document, track);
                window.SynthWindow.Open(tab, track);
                window.SynthWindow.ShowPage(show);
                window.SynthWindow.SelectModSource(show == "osc" ? 4 : 0);
                break;
            case "plugin":
                window.PluginWindow.Open(tab, track, tab.Document.AddBuiltinInsert(track, "eq"));
                break;
        }
    }

    // Two bars of eight notes, three of them selected, in a loop.
    private static void Write(SongTab tab, SongTrack track)
    {
        var (document, song) = (tab.Document, tab.Document.Song);
        var clip = document.AddMidiClip(track, 0, song.TicksPerBar * 2);
        ReadOnlySpan<int> pitches = [60, 64, 67, 72, 71, 67, 64, 62];
        var notes = new List<MidiNote>();
        for (var i = 0; i < pitches.Length; i++)
            notes.Add(new MidiNote { Pitch = pitches[i], Start = i * song.Ppq, Length = song.Ppq / 2, Velocity = 70 + (i * 7) });
        document.AddNotes(clip, notes);
        document.SetLoop(true, 0, song.TicksPerBar * 2);
        tab.SelectClip(track, clip);
        tab.SelectedNotes.AddRange(notes.GetRange(2, 3));
    }

    // A preset of the factory, whose tables are there before the window shows them, with routes and effects.
    private void SetSynth(SongDocument document, SongTrack track)
    {
        var preset = SynthPresets.All(null).Find(static p => p.Name == "Evolving Pad")!;
        document.SetTrackInstrument(track, InstrumentDescriptor.Wavetable(SynthPresets.Patch(preset)));
        foreach (var table in track.Instrument!.Patch!.Tables!.Values)
            WavetableCache.Get(table.Source, out _, table.FrameSize);
        WavetableCache.WaitForPending();
        document.AddModRoute(track, new SynthModRoute { Source = "env2", Target = "f1.cutoff", Amount = 0.4f });
        document.AddModRoute(track, new SynthModRoute { Source = "velocity", Target = "a.level", Amount = -0.2f, Bipolar = true });
        if (show != "fx")
            return;
        var eq = document.AddSynthFx(track, "eq");
        document.SetInsertParams(eq, new Dictionary<string, float>
        {
            ["lowCutOn"] = 1,
            ["lowCutFreq"] = 60,
            ["peak2Freq"] = 900,
            ["peak2Gain"] = 3,
            ["peak3Freq"] = 3000,
            ["peak3Gain"] = -4,
        }, "Golden");
        document.AddSynthFx(track, "compressor");
    }

    protected override void DisposeScene()
    {
    }
}
