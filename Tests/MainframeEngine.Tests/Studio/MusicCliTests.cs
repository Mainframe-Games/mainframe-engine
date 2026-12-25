using System.Text.Json;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Cli;
using MainframeEngine.Studio;

namespace MainframeEngine.Tests.Studio;

/// <summary><c>mfe music</c> (docs/audio/studio-cli.md): songs listed, described, edited, checked, rendered and baked without a window.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class MusicCliTests : IDisposable
{
    private const string Path = "Assets/Music/Theme.mfsong";

    private readonly string _root = Directory.CreateTempSubdirectory("mf-mfe-music").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public MusicCliTests()
    {
        File.WriteAllText(Abs(ProjectSettings.FileName), "{}");
        Directory.CreateDirectory(Abs("Assets/Music"));
        Save(Song.CreateNew());
        // A short adaptive song, made the way an agent makes one.
        Ok(Edit("""
            [
              { "op": "setSong", "tempo": 120, "render": { "tailSeconds": 0.5, "sampleRate": 24000, "sampleFormat": "pcm16" } },
              { "op": "addTrack", "name": "Bass", "preset": "Bass/Sub Bass", "volumeDb": -6 },
              { "op": "addTrack", "name": "Lead", "preset": "Square Lead", "volumeDb": -12, "pan": 0.25, "color": "#ff8800" },
              { "op": "addClip", "track": "Bass", "start": "1:1", "length": "2 bars", "notes": [["A2", 0, 960, 100], ["C#3", "1:3", "1/4", 90], ["Bb2", "2:1", "1 beat"]] },
              { "op": "addClip", "track": "Lead", "start": "2:1", "length": "1 bar", "notes": [{ "pitch": 69, "start": 0, "length": "1/8." }] },
              { "op": "addSection", "name": "Calm", "start": "1:1", "end": "2:1", "loop": true },
              { "op": "addSection", "name": "Fight", "start": "2:1", "end": "3:1", "loop": true },
              { "op": "addLayer", "name": "Melody" },
              { "op": "setTrack", "track": "Lead", "layer": "Melody" },
              { "op": "setAdaptive", "tailSeconds": 0.5 },
              { "op": "addParameter", "name": "area", "labels": ["Calm", "Fight"], "default": "Calm" },
              { "op": "addParameter", "name": "intensity", "max": 1 },
              { "op": "addCurve", "layer": "Melody", "parameter": "intensity", "points": [[0, -60], [1, 0]] },
              { "op": "addTransition", "from": "Calm", "to": "Fight", "quantize": "bar", "when": { "all": [{ "parameter": "area", "op": "==", "value": "Fight" }] } },
              { "op": "addTransition", "from": ["Fight"], "to": "Calm", "when": { "all": [{ "parameter": "area", "op": "==", "value": "Calm" }] } }
            ]
            """));
    }

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ANewSongIsEmptyAndNeverReplacesOne()
    {
        Assert.Equal(0, Run("new", "Boss"));
        Assert.Equal("Assets/Music/Boss.mfsong", _output.ToString().Trim());
        Assert.Empty(SongFormat.Load(Abs("Assets/Music/Boss.mfsong")).Song.Tracks);
        Assert.Equal(2, Run("new", "Theme"));
        Assert.NotEmpty(Load().Tracks);
        Assert.Equal(0, Run("new", "Assets/Levels/Cave.mfsong"));
        Assert.True(File.Exists(Abs("Assets/Levels/Cave.mfsong")));
    }

    private string Abs(string path) => System.IO.Path.Combine(_root, path);

    private void Save(Song song) => SongFormat.Save(song, Abs(Path));

    private Song Load() => SongFormat.Load(Abs(Path)).Song;

    private int Run(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        return MfeCli.Run(["music", .. args, "--project", _root], _output, _error);
    }

    private JsonElement Json(params string[] args)
    {
        Ok(Run([.. args, "--json"]));
        return JsonElement.Parse(_output.ToString());
    }

    private void Ok(int code) => Assert.True(code == 0, $"exit code {code}: {_error}");

    private int Edit(string edits, params string[] more)
    {
        var file = Abs("edits.json");
        File.WriteAllText(file, edits);
        return Run(["edit", Path, file, .. more]);
    }

    [Fact]
    public void TheWindowIsToldWhatToShow()
    {
        static string[] View(params string[] args) => MusicWindow.View(new CommandLine(args, MfeCli.Flags), fits: true);
        Assert.Equal(["--music-view", "pane=mixer&track=Bass%20%26%20Sub&bar=5&fit"], View("--pane", "mixer", "--track", "Bass & Sub", "--bar", "5"));
        Assert.Equal("Bass & Sub", MainframeEngine.Studio.Daw.SongViewRequest.Parse("track=Bass%20%26%20Sub").Track);
        Assert.Throws<UsageException>(static () => View("--pane", "lyrics"));
        Assert.Throws<UsageException>(static () => View("--bar", "0"));
        Assert.Throws<ArgumentException>(static () => GameHostOptions.Parse(["--music-view", "fit"]));
    }

    [Fact]
    public void EditsMakeTheSongTheyDescribe()
    {
        var song = Load();
        Assert.Equal(120, song.Tempo);
        Assert.Equal(["Bass", "Lead"], song.Tracks.Select(t => t.Name));
        Assert.Equal("factory:Bass/Sub Bass", song.Tracks[0].Instrument!.Preset);
        Assert.Equal((-12f, 0.25f, "#ff8800"), (song.Tracks[1].VolumeDb, song.Tracks[1].Pan, song.Tracks[1].Color));
        var bass = Assert.IsType<MidiClip>(Assert.Single(song.Tracks[0].Clips));
        Assert.Equal((0L, 7680L), (bass.Start, bass.Length));
        Assert.Equal([(45, 0L, 960L, 100), (49, 1920L, 960L, 90), (46, 3840L, 960L, 100)], bass.Notes.Select(n => (n.Pitch, n.Start, n.Length, n.Velocity)));
        Assert.Equal(720, ((MidiClip)song.Tracks[1].Clips[0]).Notes[0].Length); // a dotted eighth
        var adaptive = song.Adaptive!;
        Assert.Equal([(0L, 3840L, true), (3840L, 7680L, true)], adaptive.Sections.Select(s => (s.Start, s.End, s.Loop)));
        Assert.Equal(adaptive.Sections[0].Id, adaptive.Start);
        Assert.Equal(adaptive.Layers[0].Id, song.Tracks[1].Layer);
        Assert.Equal(MusicParameterKind.Labeled, adaptive.Parameters[0].Kind);
        Assert.Equal((adaptive.Sections[0].Id, adaptive.Sections[1].Id), (adaptive.Transitions[0].From[0], adaptive.Transitions[0].To));
        Assert.Equal("Fight", adaptive.Transitions[0].When!.All![0].Value.Label);
        Assert.True(SongAdaptiveValidator.CanBake(SongAdaptiveValidator.Validate(song)));
    }

    [Fact]
    public void DescribeEditRoundTrip()
    {
        // Notes in the order they were drawn, as the view leaves them, and one that overlaps another.
        Ok(Edit("""[{ "op": "addNotes", "track": "Bass", "clip": 0, "notes": [["E2", 480, 100, 1], ["A2", 0, 1200, 127]] }]"""));
        var before = File.ReadAllBytes(Abs(Path));
        var description = Json("describe", Path);
        var song = Load();

        var tracks = description.GetProperty("tracks");
        Assert.Equal(song.Tracks.Count, tracks.GetArrayLength());
        Assert.Equal(song.Adaptive!.Sections.Select(s => s.Name), description.GetProperty("adaptive").GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        var edits = new List<string>();
        for (var t = 0; t < song.Tracks.Count; t++)
        {
            var clips = tracks[t].GetProperty("clips");
            Assert.Equal(song.Tracks[t].Clips.Count, clips.GetArrayLength());
            for (var c = 0; c < clips.GetArrayLength(); c++)
            {
                var notes = clips[c].GetProperty("notes");
                Assert.Equal(((MidiClip)song.Tracks[t].Clips[c]).Notes.Count, notes.GetArrayLength());
                var id = tracks[t].GetProperty("id").GetString();
                edits.Add($$"""{ "op": "removeNotes", "track": "{{id}}", "clip": {{c}} }""");
                edits.Add($$"""{ "op": "setNotes", "track": "{{id}}", "clip": {{c}}, "notes": {{notes.GetRawText()}} }""");
            }
        }

        Ok(Edit($"[{string.Join(',', edits)}]"));
        Assert.Contains("is that already", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Abs(Path)));
    }

    [Theory]
    [InlineData("""[{ "op": "setSong", "tempo": 90 }, { "op": "setTrack", "track": "Drums", "mute": true }]""", "Edit 1 (setTrack): there is no track 'Drums'; there are t1 (Bass), t2 (Lead)")]
    [InlineData("""[{ "op": "setTrack", "track": "Bass", "volume": -3 }]""", "there is no \"volume\" here; it knows")]
    [InlineData("""[{ "op": "setNotes", "track": "Bass", "clip": 0, "notes": [["A2", 0, 960], ["H2", 0, 960]] }]""", "note 1: \"pitch\" must be a pitch")]
    [InlineData("""[{ "op": "setNotes", "track": "Bass", "clip": 3, "notes": [] }]""", "there is no clip 3: they are 0 to 0")]
    [InlineData("""[{ "op": "addClip", "track": "Bass", "start": "0:1", "length": 960 }]""", "\"start\" must be a position")]
    [InlineData("""[{ "op": "addInsert", "track": "master", "effect": "chorusse" }]""", "No built-in effect 'chorusse'.")]
    [InlineData("""[{ "op": "setTrack", "track": "Bass", "params": { "f1.cutof": 200 } }]""", "no parameter \"f1.cutof\"")]
    [InlineData("""[{ "op": "setTransition", "transition": 0, "quantize": "sometimes" }]""", "\"quantize\" must be one of immediate, beat, bar")]
    [InlineData("""[{ "op": "transpose" }]""", "there is no such edit")]
    [InlineData("""{ "edits": [] }""", "The edits are a list")]
    public void AnEditThatCannotBeMadeSavesNothing(string edits, string reason)
    {
        var before = File.ReadAllBytes(Abs(Path));
        Assert.Equal(2, Edit(edits));
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Nothing was written.", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Abs(Path)));
    }

    [Fact]
    public void ClipsNotesAndInsertsAreEditedWhereTheyAre()
    {
        Assert.Equal(0, Edit("""[{ "op": "setSong", "tempo": 90 }]""", "--check"));
        Assert.Equal(120, Load().Tempo); // --check writes nothing

        Ok(Edit("""
            { "ops": [
              { "op": "copyClip", "track": "Lead", "clip": 0, "start": "3:1", "times": 2 },
              { "op": "moveNotes", "track": "Lead", "clip": 1, "semitones": 12, "by": "1/16" },
              { "op": "setClip", "track": "Lead", "clip": 2, "start": "5:1", "length": "2 bars" },
              { "op": "removeNotes", "track": "Bass", "clip": 0, "from": "1:2", "pitch": "C#3" },
              { "op": "addInsert", "track": "Bass", "effect": "compressor" },
              { "op": "addInsert", "track": "master", "effect": "eq", "bypass": true },
              { "op": "setInsert", "track": "Bass", "insert": 0, "bypass": true },
              { "op": "setTrack", "track": "Bass", "index": 1, "params": { "f1.cutoff": 500 } },
              { "op": "removeLayer", "layer": "Melody" }
            ] }
            """, "--json"));
        var created = JsonElement.Parse(_output.ToString()).GetProperty("created");
        Assert.Equal([1, 2], created.EnumerateArray().Where(c => c.TryGetProperty("clip", out _)).Select(c => c.GetProperty("clip").GetInt32()));

        var song = Load();
        Assert.Equal(["Lead", "Bass"], song.Tracks.Select(t => t.Name));
        var clips = song.Tracks[0].Clips.Cast<MidiClip>().ToList();
        Assert.Equal([(3840L, 3840L), (7680L, 3840L), (15360L, 7680L)], clips.Select(c => (c.Start, c.Length)));
        Assert.Equal([(69, 0L), (81, 240L), (69, 0L)], clips.Select(c => (c.Notes[0].Pitch, c.Notes[0].Start)));
        Assert.Equal([45, 46], ((MidiClip)song.Tracks[1].Clips[0]).Notes.Select(n => n.Pitch));
        Assert.True(Assert.Single(song.Tracks[1].Inserts).Bypass);
        Assert.Equal("eq", Assert.Single(song.Master.Inserts).Builtin);
        Assert.Equal(500, song.Tracks[1].Instrument!.Patch!.Params!["f1.cutoff"]);
        Assert.Null(song.Tracks[0].Layer);
        Assert.Empty(song.Adaptive!.Curves);
    }

    [Fact]
    public void ListAndBakeSayWhetherTheBakeIsCurrent()
    {
        string Bake() => Json("list").GetProperty("songs")[0].GetProperty("bake").GetString()!;
        Assert.Equal("none", Bake());
        var baked = Json("bake", "theme");
        Assert.Equal("Assets/Music/Theme.mfmusic", baked.GetProperty("music").GetString());
        Assert.Equal(3, baked.GetProperty("rendered").GetArrayLength()); // Main in both sections, Melody in Fight only
        Assert.Equal("current", Bake());
        Assert.Equal(3, Json("bake", Path).GetProperty("reused").GetArrayLength());

        Ok(Edit("""[{ "op": "moveNotes", "track": "Lead", "clip": 0, "semitones": 3 }]"""));
        Assert.Equal("stale", Bake());
        Assert.Contains(Json("check", Path).GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "stale-bake");
        Assert.Single(Json("bake", Path).GetProperty("rendered").EnumerateArray());
    }

    [Fact]
    public void CheckFindsWhatAnEarWould()
    {
        var clean = Json("check", Path);
        Assert.True(clean.GetProperty("ok").GetBoolean());
        Assert.Empty(clean.GetProperty("problems").EnumerateArray());
        var levels = clean.GetProperty("levels").EnumerateArray().ToList();
        Assert.Equal(["song, start to end", "Calm", "Fight"], levels.Select(l => l.GetProperty("name").GetString()));
        Assert.All(levels, l => Assert.InRange(l.GetProperty("lufs").GetDouble(), -40, -3));

        Ok(Edit("""
            [
              { "op": "removeAdaptive" },
              { "op": "setTrack", "track": "Bass", "volumeDb": 18 },
              { "op": "setTrack", "track": "Lead", "volumeDb": -90 },
              { "op": "addTrack", "name": "Voice", "kind": "audio" },
              { "op": "addClip", "track": "Voice", "start": "1:1", "length": "1 bar", "file": "Assets/Music/gone.wav" },
              { "op": "addTrack", "name": "Spare", "patch": { "tables": { "a": { "source": "basic/none" } } } }
            ]
            """));
        Assert.Equal(1, Run("check", Path, "--json"));
        var problems = JsonElement.Parse(_output.ToString()).GetProperty("problems").EnumerateArray()
            .Select(p => (p.GetProperty("code").GetString(), p.TryGetProperty("subject", out var s) ? s.GetString() : null)).ToList();
        Assert.Contains(("missing-sound", "t3"), problems);
        Assert.Contains(("clipping", null), problems);
        Assert.Contains(("silent-track", "t2"), problems);
        Assert.Contains(("silent-track", "t4"), problems);
        Assert.Contains(("sound", "t4"), problems); // a wavetable that is not there
        Assert.DoesNotContain(problems, p => p.Item2 == "t1");
    }

    [Fact]
    public void RenderWritesTheSongOrAPartOfIt()
    {
        var part = Abs("part.wav");
        var result = Json("render", Path, "--out", part, "--from", "2", "--to", "2");
        Assert.Equal(2.0, result.GetProperty("seconds").GetDouble(), 2);
        Assert.InRange(result.GetProperty("peakDb").GetDouble(), -40, 0);
        Assert.Equal(44 + 48000 * 4, new FileInfo(part).Length); // 2 s of 16-bit stereo at 24 kHz
        Assert.False(File.Exists(part + ".mfmeta"));

        // The part is the same sound the whole song has there.
        var whole = SongRenderer.RenderToBuffer(Load(), out _, cancellation: TestContext.Current.CancellationToken);
        var samples = WavSamples(part);
        for (var i = 0; i < samples.Length; i += 997)
            Assert.Equal(whole[96000 + i], samples[i], 1e-3f);

        Assert.Equal(2.0, Json("render", Path, "--out", part, "--section", "calm").GetProperty("seconds").GetDouble(), 0.6);
        Ok(Run("render", Path));
        var file = PluginHostClient.IsAvailable ? "Theme.ogg" : "Theme.wav";
        Assert.True(File.Exists(Abs("Assets/Music/" + file)));
        Assert.Contains("Assets/Music/" + file, _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, Run("render", Path, "--from", "2"));
        Assert.Equal(2, Run("render", Path, "--out", part, "--section", "Boss"));
        Assert.Equal(2, Run("render", "Nothing"));
        Assert.Contains("no song 'Nothing'", _error.ToString(), StringComparison.Ordinal);
    }

    private static float[] WavSamples(string path)
    {
        var bytes = File.ReadAllBytes(path).AsSpan(44);
        var samples = new float[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(bytes[(i * 2)..]) / 32768f;
        return samples;
    }

    [Fact]
    public void AVst3InstrumentOfAnOlderSongIsNamed()
    {
        var song = Load();
        song.Tracks[1].Instrument = new InstrumentDescriptor { Plugin = new PluginDescriptor { Format = "VST3", Name = "Vital" } };
        Save(song);
        Assert.Equal("Lead: Vital", Assert.Single(Json("render", Path, "--out", Abs("x.wav")).GetProperty("notPlayed").EnumerateArray()).GetString());
        Assert.Contains(Json("check", Path).GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "not-played");
        Ok(Run("describe", Path));
        Assert.Contains("not played: Vital", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void EditsTakeThePluginsOfTheComputer()
    {
        var catalog = new PluginCatalog([
            new("S1", "Synth", "Fake", "1.0", "Instrument", true, "/fake/S1.vst3"), new("H1", "Half", "Fake", "1.0", "Fx", false, "/fake/H1.vst3"),
            new("H2", "Half", "Other", "1.0", "Fx", false, "/fake/H2.vst3")]);
        using var song = SongDocument.Load(Abs(Path));
        void Apply(string edits)
        {
            using var json = JsonDocument.Parse(edits);
            SongEdits.Apply(song, json.RootElement, plugins: catalog);
        }

        Apply("""[{ "op": "setTrack", "track": "Bass", "plugin": "synth" }, { "op": "addInsert", "track": "Bass", "plugin": "Half (Other)" }, { "op": "addInsert", "track": "master", "plugin": "H1", "bypass": true }]""");
        var bass = song.Song.Tracks[0];
        Assert.Equal(("S1", "vst3"), (bass.Instrument!.Plugin!.ClassId, bass.Instrument.Plugin.Format));
        Assert.Equal("H2", Assert.Single(bass.Inserts).Plugin!.ClassId);
        Assert.True(Assert.Single(song.Song.Master.Inserts).Bypass);
        Assert.Null(SongCheck.Unplayed(bass, catalog));
        Assert.Equal("Synth (Fake), Half", SongCheck.Unplayed(bass));
        foreach (var (plugin, message) in new[] { ("Half", "several plugins"), ("Synth", "not an effect"), ("Gone", "mfe music plugins") })
            Assert.Contains(message, Assert.Throws<SongEditException>(() => Apply($$"""[{ "op": "addInsert", "track": "Bass", "plugin": "{{plugin}}" }]""")).Message, StringComparison.Ordinal);
        Assert.Throws<SongEditException>(() => Apply("""[{ "op": "setTrack", "track": "Bass", "plugin": "S1", "preset": "Bass/Sub Bass" }]"""));
    }

    [Fact]
    public void TheTextNamesTheNotesOfEachBarAndTheListsWhatThereIs()
    {
        Ok(Run("describe", Path));
        var text = _output.ToString();
        Assert.Contains("bar 1: A2@1+1 C#3@3+1", text, StringComparison.Ordinal);
        Assert.Contains("section s1 Calm: bar 1, loops", text, StringComparison.Ordinal);
        Assert.Contains("Calm to Fight when area == Fight, at bar", text, StringComparison.Ordinal);
        Ok(Run("describe", Path, "--no-notes"));
        Assert.DoesNotContain("A2@", _output.ToString(), StringComparison.Ordinal);

        Assert.Contains(Json("presets").GetProperty("presets").EnumerateArray(), p => p.GetProperty("name").GetString() == "Bass/Reese");
        Assert.Contains(Json("effects", "wavetable").GetProperty("effects")[0].GetProperty("params").EnumerateArray(), p => p.GetProperty("id").GetString() == "f1.cutoff");
        Ok(Run("effects"));
        Assert.Contains("compressor", _output.ToString(), StringComparison.Ordinal);
    }
}
