using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>Studio over an empty game (issue #387), with a song of a project in the temp folder.</summary>
/// <param name="host">The command line.</param>
/// <param name="show"><c>empty</c>: no song. <c>song</c>: a clip of eight notes in the piano roll. <c>adaptive</c> and <c>curves</c>: the song made adaptive, with the mixer or the curves.
/// <c>osc</c>, <c>matrix</c>, <c>fx</c>: a page of the window of its synth. <c>plugin</c>: the window of an effect.
/// <c>impact</c>, <c>granular</c>: a sound in place of the song.</param>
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
        PluginCatalog.Current = PluginCatalog.Empty; // not those of the computer it runs on
        Tree.Studio = _studio = new StudioTool(Tree, Directory.CreateDirectory(project).FullName, settingsPath: null);
        _studio.Open();
        if (show == "empty")
            return;

        var window = _studio.Window!;
        if (show is "impact" or "granular")
        {
            OpenSound(window, project);
            return;
        }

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

    private void OpenSound(DawWindow window, string project)
    {
        var folder = Directory.CreateDirectory(Path.Combine(project, "Assets", "Audio")).FullName;
        if (show == "impact")
        {
            var pan = ImpactSound.Of(ImpactMaterial.Metal, size: 0.4f, fullImpulse: 2f);
            (pan.ModesSize, pan.Click) = (0.4f, 0.12f);
            pan.Modes = [new(212f, 2.1f, 0.8f), new(590f, 1.4f, 1f), new(601f, 0.9f, 0.35f), new(1377f, 0.6f, 0.6f), new(3120f, 0.25f, 0.3f), new(5200f, 0.1f, 0.08f)];
            window.CreateSound(Path.Combine(folder, "Pan.mfres"), pan);
        }
        else
        {
            // Two seconds of gusts.
            var random = new Random(5);
            var samples = new float[96000];
            var low = 0f;
            for (var i = 0; i < samples.Length; i++)
                samples[i] = (low += 0.2f * (random.NextSingle() * 2f - 1f - low)) * (0.7f + 0.6f * MathF.Sin(i * 0.0003f));
            var recording = Path.Combine(folder, "gusts.wav");
            WavWriter.Write(recording, samples, 1, 48000);
            var wind = new GranularSound
            {
                Parameters = [new GranularParameter { Name = "speed", Max = 30f, Default = 8f }],
                Layers =
                [
                    new GranularLayer
                    {
                        Clips = [ResourceLoader.Load<AudioStream>(recording)],
                        RegionStart = 0.3f,
                        RegionEnd = 1.6f,
                        LengthMs = 400f,
                        Curves =
                        [
                            new GranularCurve { Parameter = "speed", Target = GranularTarget.Cutoff, Shape = MusicCurveShape.Smooth, Points = [new(0f, 200f), new(12f, 1500f), new(30f, 9000f)] },
                            new GranularCurve { Parameter = "speed", Points = [new(0f, -40f), new(30f, 0f)] },
                        ],
                    },
                    new GranularLayer(),
                ],
            };
            window.CreateSound(Path.Combine(folder, "Wind.mfres"), wind);
        }

        if (window.Sound is null)
            Fail("The sound was not opened.");
        else if (show == "impact")
            window.SoundPanel.Pad.Last = (0.4f, 0.4f);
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
